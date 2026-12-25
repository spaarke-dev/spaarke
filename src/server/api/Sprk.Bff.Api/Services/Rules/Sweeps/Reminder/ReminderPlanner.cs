using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;

/// <summary>The open-Task reads of the reminder sweep: bounded, keyset-paged, the same trust filter as the miss sweep's.</summary>
internal static class ReminderQuery
{
    private const string TaskId = EngineEventColumns.Table + "id";

    internal static readonly IReadOnlyList<string> Columns =
    [
        EngineEventColumns.Source, .. EngineEventColumns.RequiredStamps, .. EngineTaskRow.CreatorColumns, EngineEventColumns.OfficeTimeZone,
        EventStateColumns.StatusCode, EventStateColumns.StateCode, EventStateColumns.DueDate, EngineEventColumns.ConfirmationState,
        EngineEventColumns.MemberKey, .. MissQuery.SlotColumns, EngineEventColumns.SourceAction, EngineEventColumns.IntentKey,

        // The origin check of the recipients (EngineTaskOrigin) reads it.
        Execution.Outcomes.Events.CreateTaskHandler.TypeCodeColumn,
    ];

    /// <summary>
    /// A reminder months before a date clamps to the month's end (31 March minus one month is 28 February), so a due date up to three days past
    /// "today plus the months" can already have its reminder.
    /// </summary>
    private const int MonthEndDays = 3;

    /// <summary>
    /// The due dates a run reads: from the earliest local "today" anywhere to the longest of <paramref name="horizons"/> after the latest one. The decision per row uses the
    /// Task's own office date; this range only bounds the read.
    /// </summary>
    internal static (DateOnly From, DateOnly To) Range(DateTimeOffset nowUtc, IReadOnlyCollection<Spaarke.Rules.Model.ParametersPeriod> horizons)
    {
        var utc = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        var latest = utc.AddDays(1);
        return (utc.AddDays(-1), horizons.Max(h => latest.AddMonths(h.TotalMonths).AddDays(h.TotalMonths > 0 ? MonthEndDays : h.Days)));
    }

    internal static QueryExpression Page(DateOnly from, DateOnly to, Guid? after, int pageSize, Guid app)
    {
        var query = Open(app, pageSize);
        query.Criteria.AddCondition(EventStateColumns.DueDate, ConditionOperator.OnOrAfter, from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified));
        query.Criteria.AddCondition(EventStateColumns.DueDate, ConditionOperator.OnOrBefore, to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified));
        if (after is { } last)
            query.Criteria.AddCondition(TaskId, ConditionOperator.GreaterThan, last);
        query.AddOrder(TaskId, OrderType.Ascending);
        return query;
    }

    /// <summary>One Task, by the same filter: a Task that has closed, or is not the engine's, is not returned.</summary>
    internal static QueryExpression One(Guid task, Guid app)
    {
        var query = Open(app, 1);
        query.Criteria.AddCondition(TaskId, ConditionOperator.Equal, task);
        return query;
    }

    private static QueryExpression Open(Guid app, int top)
    {
        if (app == Guid.Empty)
            throw new ArgumentException("The application's systemuser is required.", nameof(app));
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet([.. Columns]), TopCount = top, NoLock = true };
        query.Criteria.AddCondition(EngineEventColumns.Source, ConditionOperator.Equal, EngineEventColumns.EngineSourceValue);
        query.Criteria.AddCondition(EventStateColumns.StateCode, ConditionOperator.Equal, EventStatusCode.StateActive);
        query.Criteria.AddCondition(EventStateColumns.StatusCode, ConditionOperator.In,
            EventStatusCode.Draft, EventStatusCode.Open, EventStatusCode.OnHold, EventStatusCode.Reassigned);
        query.Criteria.AddCondition(EngineEventColumns.RuleKey, ConditionOperator.NotNull);
        query.Criteria.AddCondition(RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(RunRecorder.CreatedOnBehalfByColumn, ConditionOperator.Null);
        query.Criteria.AddCondition(RecordCreatorPersonColumn.LogicalName, ConditionOperator.Null);
        query.Criteria.AddCondition(EngineEventColumns.OfficeTimeZone, ConditionOperator.NotNull);
        var notHeld = new FilterExpression(LogicalOperator.Or);
        notHeld.AddCondition(EngineEventColumns.ConfirmationState, ConditionOperator.Null);
        notHeld.AddCondition(EngineEventColumns.ConfirmationState, ConditionOperator.NotEqual, (int)EngineConfirmationState.Pending);
        query.Criteria.AddFilter(notHeld);
        return query;
    }
}

/// <summary>One Task's plan. <see cref="Plan"/> is null when the release could not be read now: a fault to retry, never "nothing due".</summary>
internal sealed record TaskReminderPlan(Entity Task, DateOnly DueDate, ReminderPlan? Plan, DateTimeZone? Office = null);

/// <summary>What one open Task's reminders are computed from.</summary>
internal sealed record TaskReminderBasis(
    Entity Task, DateOnly DueDate, DateOnly Today, DateTimeZone Office, RuleReminders Rule, IReadOnlyList<ReminderRow> Rows, IReadOnlySet<string>? SlotRoles);

/// <summary>
/// spaarke-rules-engine-r1 task 412: what each Task's reminders are now, from the Task's stamps, its release and its rows. The sweep asks it to
/// decide what to queue and the delivery job asks it AGAIN before sending, so a Task closed or moved in between sends nothing stale.
/// </summary>
internal sealed class ReminderPlanner
{
    internal const string NotOpenWorkCode = "reminder.not_open_work";
    internal const string NoDueDateCode = "reminder.no_due_date";
    internal const string RuleUnresolvedCode = "reminder.rule_unresolved";
    internal const string ReleaseUnavailableCode = "reminder.release_unavailable";

    private readonly ReminderStore _store;
    private readonly ReleaseRulesReader _releases;

    // One scope is one run (or one job), so a release is read once per run and a fault is never kept.
    private readonly Dictionary<string, ReleaseBundleContent?> _content = new(StringComparer.Ordinal);

    public ReminderPlanner(ReminderStore store, ReleaseRulesReader releases)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _releases = releases ?? throw new ArgumentNullException(nameof(releases));
    }

    /// <summary>Test seam: how a release's content is read.</summary>
    internal Func<string, CancellationToken, Task<ReleaseContentRead>>? ReleaseSource { get; init; }

    /// <summary>Test seam: how the applied release's content is read.</summary>
    internal Func<CancellationToken, Task<ReleaseContentRead>>? CurrentSource { get; init; }

    /// <summary>
    /// How long before a due date the applied release's reminders start, one entry per reminder. The sweep reads at least that far ahead, so a short
    /// <c>dispatchHorizon</c> setting cannot silence a reminder, a Mandatory rule's included. Null: the release could not be read now.
    /// </summary>
    internal async Task<IReadOnlyList<Spaarke.Rules.Model.ParametersPeriod>?> OffsetsInUseAsync(CancellationToken ct)
    {
        try
        {
            var read = await (CurrentSource ?? _releases.ReadCurrentContentAsync)(ct).ConfigureAwait(false);
            return read.State switch
            {
                ReleaseContentState.Found => read.Content!.Parameters.SelectMany(p => p.ReminderSets).SelectMany(s => s.Reminders).Select(r => r.Before).ToList(),
                ReleaseContentState.NotFound => [],
                _ => null,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    internal async Task<IReadOnlyList<TaskReminderPlan>> PlanAsync(
        IReadOnlyList<Entity> tasks, ReminderSettings settings, Guid app, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(settings);
        if (tasks.Count == 0)
            return [];

        var rows = (await _store.ReadAsync(tasks.Select(t => t.Id).ToList(), app, ct).ConfigureAwait(false)).ToLookup(r => r.TaskId);
        var plans = new List<TaskReminderPlan>(tasks.Count);
        foreach (var task in tasks)
            plans.Add(await PlanOneAsync(task, rows[task.Id].ToList(), settings, app, now, ct).ConfigureAwait(false));
        return plans;
    }

    /// <summary>One Task's basis for a person's request, or the plan that says why it has none (see <see cref="TaskReminderPlan"/>).</summary>
    internal async Task<(TaskReminderBasis? Basis, TaskReminderPlan? Without)> BasisAsync(
        Entity task, ReminderSettings settings, Guid app, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(settings);
        return await BasisOfAsync(task, await _store.ReadAsync([task.Id], app, ct).ConfigureAwait(false), settings, app, now, ct).ConfigureAwait(false);
    }

    private async Task<TaskReminderPlan> PlanOneAsync(
        Entity task, IReadOnlyList<ReminderRow> rows, ReminderSettings settings, Guid app, DateTimeOffset now, CancellationToken ct)
    {
        var (basis, without) = await BasisOfAsync(task, rows, settings, app, now, ct).ConfigureAwait(false);
        return basis is null ? without! : new TaskReminderPlan(task, basis.DueDate,
            ReminderResolver.Plan(basis.Rule, settings, rows, basis.DueDate, basis.Today, now, basis.Office, basis.SlotRoles), basis.Office);
    }

    private async Task<(TaskReminderBasis? Basis, TaskReminderPlan? Without)> BasisOfAsync(
        Entity task, IReadOnlyList<ReminderRow> rows, ReminderSettings settings, Guid app, DateTimeOffset now, CancellationToken ct)
    {
        // The query is only an optimisation: every row is judged again here (K3, and a zone that does not read is skipped, never UTC).
        var zone = EngineEventColumns.ReadOfficeTimeZone(task, app);
        if (zone.Zone is not { } office)
            return (null, new TaskReminderPlan(task, default, ReminderPlan.Empty(zone.ReasonCode!)));
        if (!EngineTaskRow.IsOpenWork(task))
            return (null, new TaskReminderPlan(task, default, ReminderPlan.Empty(NotOpenWorkCode)));
        if (task.GetAttributeValue<DateTime?>(EventStateColumns.DueDate) is not { } stored)
            return (null, new TaskReminderPlan(task, default, ReminderPlan.Empty(NoDueDateCode)));

        var due = DateOnly.FromDateTime(stored);
        var today = Instant.FromDateTimeOffset(now).InZone(office).Date.ToDateOnly();
        if (today > due)
            return (null, new TaskReminderPlan(task, due, new ReminderPlan([], [], new Dictionary<string, int>())));

        var (content, unavailable) = await ContentOfAsync(task.GetAttributeValue<string>(EngineEventColumns.ReleaseId), ct).ConfigureAwait(false);
        if (unavailable)
            return (null, new TaskReminderPlan(task, due, null, office));

        var rule = content is null ? null : ReminderResolver.RuleOf(
            content, task.GetAttributeValue<string>(EngineEventColumns.RuleKey), task.GetAttributeValue<string>(EngineEventColumns.RuleVersion),
            task.GetAttributeValue<string>(EngineEventColumns.MemberKey));
        if (rule is null)
            return (null, new TaskReminderPlan(task, due, ReminderPlan.Empty(RuleUnresolvedCode), office));
        var slotRoles = MissNotifier.SlotContacts(task).Count == 0 ? null : ReminderResolver.SlotRolesOf(TaskAssigneeRoles.Effective(
            task.GetAttributeValue<string>(Execution.Outcomes.Events.CreateTaskHandler.TypeCodeColumn), task.GetAttributeValue<string>(EngineEventColumns.RuleKey),
            rule.Assignees, settings.Assignees ?? TaskAssigneeSettings.None));
        return (new TaskReminderBasis(task, due, today, office, rule, rows, slotRoles), null);
    }

    private async Task<(ReleaseBundleContent? Content, bool Unavailable)> ContentOfAsync(string? releaseId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(releaseId))
            return (null, false);
        if (_content.TryGetValue(releaseId, out var known))
            return (known, false);

        ReleaseContentRead read;
        try
        {
            read = await (ReleaseSource ?? _releases.ReadReleaseContentAsync)(releaseId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, true);
        }

        // Broken (a quarantined or changed bundle) can be repaired, so like Pending it is retried and shows as a failed run.
        if (read.State is ReleaseContentState.Pending or ReleaseContentState.Broken)
            return (null, true);
        return (_content[releaseId] = read.State == ReleaseContentState.Found ? read.Content : null, false);
    }
}
