using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Timeline;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>What <see cref="LeftOutTaskVisibility.ReasonAsync"/> says. <see cref="NotShown"/> is the default on purpose.</summary>
internal enum LeftOutReasonState
{
    /// <summary>The person may not see that the Task was left out, so nothing is said, not even whether there is a reason.</summary>
    NotShown = 0,

    /// <summary>No reason was given.</summary>
    None,

    /// <summary>The text is in <see cref="LeftOutReason.Text"/>.</summary>
    Shown,

    /// <summary>A reason was given and cannot be shown now: its text is not there, not readable or not about this Task. The Task stays left out.</summary>
    CannotBeShown,
}

/// <summary>The reason for leaving out one Task, for one person.</summary>
/// <param name="State">What can be said.</param>
/// <param name="Text">The text; set only for <see cref="LeftOutReasonState.Shown"/>.</param>
internal sealed record LeftOutReason(LeftOutReasonState State, string? Text = null)
{
    // The text is not printed.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("State = ").Append(State);
        return true;
    }
}

/// <summary>
/// Whether a person may be shown that a Task was left out when an Action was recorded (spaarke-rules-engine-r1 task 408b-2): only with Read on the Action AND on the right the
/// Task would be on, each asked as that person. The ONE place that decides it: every output that shows a left-out Task, its reason, its person or one of its dates asks here
/// first, for each Task. For a person who may not see it, the output is the one there would be without a choice.
/// </summary>
/// <remarks>
/// <para><b>No check of its own.</b> The right: <see cref="ICandidateAccess.CanCallerReadAsync"/>, the fact source's answer to the person as a yes or no. The Action: the person's own
/// Dataverse read of the row (<see cref="IDataverseUserClient"/>), as the timeline reads it. A question that is not answered is a no.</para>
/// <para><b>One answer per record.</b> The service is scoped, and keeps its answers for the request, each under the person who asked.</para>
/// <para><b>The timeline's own read.</b> The timeline has read its Actions as the person already, by the same client: <see cref="ShownTo"/> takes that answer, so none of them is
/// asked for twice. It answers for Actions only. The right a Task would be on is always asked, also when it is the one the timeline was opened for.</para>
/// <para><b>The reason.</b> <see cref="ReasonAsync"/> is the one way to the text a person gave. It asks the same two questions first.</para>
/// <para><b>Logs (ADR-015).</b> Ids and exception type names only.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="ICandidateAccess"/>, which is used here, answers for a right; nothing answers
/// for an Action and a right together. (2) Extension: that one is the intake's, about a candidate, which a left-out Task has none of.
/// (3) Cost of doing nothing: each output decides on its own who sees a person's choice and the reason for it, and one of them asks for the right only.</para>
/// </remarks>
public sealed class LeftOutTaskVisibility
{
    private const string EventSet = "sprk_events";
    private const string EventIdColumn = "sprk_eventid";

    private readonly IServiceProvider _services;
    private readonly IDataverseUserClient _user;
    private readonly ILogger<LeftOutTaskVisibility> _logger;
    private readonly Dictionary<(ClaimsPrincipal Person, Guid Action), bool> _actions = new();
    private readonly Dictionary<(ClaimsPrincipal Person, Guid Right), bool> _rights = new();

    /// <summary>Creates the service.</summary>
    public LeftOutTaskVisibility(IServiceProvider services, IDataverseUserClient user, ILogger<LeftOutTaskVisibility> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _user = user ?? throw new ArgumentNullException(nameof(user));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Takes the Actions of <paramref name="read"/>, which <see cref="ActualEventReader"/> has just read as <paramref name="person"/> in this request, as readable for them. Only a
    /// read that answered, and only the rows it shows as an Action: a Task's source Action is no such row. Only the timeline calls this (<c>LeftOutTaskOutputGuardTests</c>).
    /// </summary>
    /// <param name="person">The user the events were read as.</param>
    /// <param name="read">The reader's own answer.</param>
    internal void ShownTo(ClaimsPrincipal person, ActualEventsResult read)
    {
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(read);
        if (read.Outcome != ActualEventsOutcome.Ok)
            return;
        foreach (var action in read.Events.Where(e => e.Kind == ActualEventKind.Action && e.EventId != Guid.Empty))
            _actions[(person, action.EventId)] = true;
    }

    /// <summary>Whether <paramref name="person"/>, the signed-in user of this request, may be shown a Task left out of <paramref name="actionId"/>.</summary>
    /// <param name="person">The user.</param>
    /// <param name="actionId">The Action the choice was made for.</param>
    /// <param name="taskRightId">The right the Task would be on, which is not always the Action's own.</param>
    /// <param name="ct">The cancellation token.</param>
    public async Task<bool> MayShowAsync(ClaimsPrincipal person, Guid actionId, Guid taskRightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(person);
        if (actionId == Guid.Empty || taskRightId == Guid.Empty)
            return false;
        return await AnswerAsync(_rights, (person, taskRightId), () => _services.GetRequiredService<ICandidateAccess>().CanCallerReadAsync(taskRightId, person, ct), "right", ct).ConfigureAwait(false)
               && await AnswerAsync(_actions, (person, actionId), () => CanReadActionAsync(actionId, ct), "Action", ct).ConfigureAwait(false);
    }

    /// <summary>The reason <paramref name="task"/> was left out, for <paramref name="person"/>, who is asked about as in <see cref="MayShowAsync"/> before anything is read.</summary>
    /// <param name="person">The user.</param>
    /// <param name="choice">The stored choice.</param>
    /// <param name="task">One of its Tasks.</param>
    /// <param name="ct">The cancellation token.</param>
    internal async Task<LeftOutReason> ReasonAsync(ClaimsPrincipal person, StoredTaskChoice choice, RunLeftOutTask task, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(choice);
        ArgumentNullException.ThrowIfNull(task);
        if (!await MayShowAsync(person, choice.ActionId, task.RightId, ct).ConfigureAwait(false))
            return new LeftOutReason(LeftOutReasonState.NotShown);
        if (!task.HasReason)
            return new LeftOutReason(LeftOutReasonState.None);
        return await _services.GetRequiredService<RunRecorder>().ReadReasonAsync(choice, task, ct).ConfigureAwait(false) is { } text
            ? new LeftOutReason(LeftOutReasonState.Shown, text)
            : new LeftOutReason(LeftOutReasonState.CannotBeShown);
    }

    private async Task<bool> AnswerAsync(Dictionary<(ClaimsPrincipal, Guid Id), bool> asked, (ClaimsPrincipal, Guid Id) key, Func<Task<bool>> ask, string what, CancellationToken ct)
    {
        if (asked.TryGetValue(key, out var known))
            return known;
        try
        {
            return asked[key] = await ask().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CHOICE] whether the {Record} {RecordId} can be read did not answer ({ExceptionType}); taken for no.", what, key.Id, ex.GetType().Name);
            return asked[key] = false;
        }
    }

    private async Task<bool> CanReadActionAsync(Guid actionId, CancellationToken ct)
    {
        var response = await _user.GetAsync($"{EventSet}({actionId.ToString("D", CultureInfo.InvariantCulture)})?$select={EventIdColumn}", ct).ConfigureAwait(false);
        return response is { IsSuccess: true, Body: { ValueKind: JsonValueKind.Object } body }
               && body.TryGetProperty(EventIdColumn, out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var read) && read == actionId;
    }
}
