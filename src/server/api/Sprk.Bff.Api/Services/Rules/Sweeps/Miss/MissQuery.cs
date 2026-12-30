using System.Security.Cryptography;
using System.Text;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Miss;

/// <summary>
/// The miss sweep's read (task 411b; FR-21, NFR-05; the M6 query shape of <c>notes/volume-model.md</c>): open engine Tasks whose working due
/// date is on or before the latest date any office can already be past, a bounded page at a time, keyset-paged on the row id.
/// </summary>
/// <remarks>
/// <para><b>M6 shape.</b> Filters on origin Engine, statecode Active, the open-work statuses and <c>sprk_duedate</c>, so the plan can use the due
/// date and status index the M6 target names (miss and reminder sweeps ≤ 5 min over 220,000+ open Tasks). Task 016 has not measured it yet:
/// it MUST be measured before production (task 411 notes). Never unbounded: <see cref="MissSweepOptions.EffectivePageSize"/> rows a page,
/// <see cref="MissSweepOptions.EffectiveMaxPages"/> pages a run.</para>
/// <para><b>Permanent skips filtered out (uac-r2 411 pass 1 F1).</b> Rows another person made, rows without a zone, watch items and held
/// (Pending) items never become misses, so the read leaves them out (creator, zone, member key and confirmation state, besides the M6 due date
/// and status); task 016 measures the M6 shape WITH these filters. A row that still cannot be marked (an invalid zone, a writer refusal) is
/// passed by the run's cursor (<see cref="MissSweepService"/>), so it cannot hold back the rows after it.</para>
/// <para><b>Why a keyset, not a paging cookie.</b> A row the run marks leaves the result set; a cookie over a set that shrinks while it is read
/// can skip rows. "id greater than the last id read" cannot.</para>
/// <para><b>Date bound.</b> No office is more than one calendar day ahead of UTC (TZDB offsets stop at +14:00), so a Task due after today's UTC
/// date cannot yet be missed anywhere: the query asks for due dates on or before today's UTC date, and each row's own office zone decides
/// (<see cref="MissDecision.Decide"/>).</para>
/// </remarks>
internal static class MissQuery
{
    /// <summary>The Task's assignee slots (task 421: <c>sprk_assignedto</c>, <c>sprk_assignedto1</c>, <c>sprk_assignedto2</c>), read for the notice (task 411d).</summary>
    internal static IReadOnlyList<string> SlotColumns { get; } = TaskAssigneeRoles.Slots.Select(s => s.Column).ToArray();

    /// <summary>
    /// Every column a row is decided and noticed on: the stamps, the K3 creator columns, the zone, the state, the due date, the member key, the
    /// slots, and the source Action and intent key the notice's fallback checks the Task's link with (<see cref="MissNotifier.FallbackRecipientsAsync"/>).
    /// </summary>
    internal static IReadOnlyList<string> Columns { get; } = EngineRowSeal.With(
    [
        EventStateColumns.StatusCode, EventStateColumns.StateCode, EventStateColumns.DueDate, EngineEventColumns.ConfirmationState, .. SlotColumns,
    ]);

    /// <summary>
    /// One page: rows after <paramref name="after"/> (by id), at most <paramref name="pageSize"/>, due on or before <paramref name="latestDue"/>,
    /// without the rows the sweep would skip for good (uac-r2 411 pass 1 F1): created by <paramref name="app"/> for nobody, with a zone, not a
    /// watch item, not held Pending. These filters only narrow the read: <see cref="MissDecision.Decide"/> and the writer re-check every row.
    /// </summary>
    internal static QueryExpression Page(DateOnly latestDue, Guid? after, int pageSize, Guid app)
    {
        if (app == Guid.Empty)
            throw new ArgumentException("The application's systemuser is required.", nameof(app));
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, MissSweepOptions.MinPageSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MissSweepOptions.MaxPageSize);

        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet([.. Columns]),
            TopCount = pageSize,
            NoLock = true,
        };
        query.Criteria.AddCondition(EngineEventColumns.Source, ConditionOperator.Equal, EngineEventColumns.EngineSourceValue);
        query.Criteria.AddCondition(EventStateColumns.StateCode, ConditionOperator.Equal, EventStatusCode.StateActive);
        query.Criteria.AddCondition(EventStateColumns.StatusCode, ConditionOperator.In,
            EventStatusCode.Draft, EventStatusCode.Open, EventStatusCode.OnHold, EventStatusCode.Reassigned);
        query.Criteria.AddCondition(EventStateColumns.DueDate, ConditionOperator.OnOrBefore, latestDue.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified));
        query.Criteria.AddCondition(EngineEventColumns.RuleKey, ConditionOperator.NotNull);

        // uac-r2 411 pass 1 F1: the permanent skips stay out of the read, so they cannot fill the page budget ahead of a real miss.
        query.Criteria.AddCondition(Evaluation.RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(Evaluation.RunRecorder.CreatedOnBehalfByColumn, ConditionOperator.Null);
        query.Criteria.AddCondition(RecordCreatorPersonColumn.LogicalName, ConditionOperator.Null);
        query.Criteria.AddCondition(EngineEventColumns.OfficeTimeZone, ConditionOperator.NotNull);
        var notWatch = new FilterExpression(LogicalOperator.Or);
        notWatch.AddCondition(EngineEventColumns.MemberKey, ConditionOperator.Null);
        notWatch.AddCondition(EngineEventColumns.MemberKey, ConditionOperator.NotEqual, EngineEventWriter.WatchMemberKey);
        query.Criteria.AddFilter(notWatch);
        var notHeld = new FilterExpression(LogicalOperator.Or);
        notHeld.AddCondition(EngineEventColumns.ConfirmationState, ConditionOperator.Null);
        notHeld.AddCondition(EngineEventColumns.ConfirmationState, ConditionOperator.NotEqual, (int)EngineConfirmationState.Pending);
        query.Criteria.AddFilter(notHeld);
        if (after is { } last)
            query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.GreaterThan, last);
        query.AddOrder($"{EngineEventColumns.Table}id", OrderType.Ascending);
        return query;
    }

    /// <summary>The latest due date that can already be missed in some office at <paramref name="nowUtc"/>: today's UTC date.</summary>
    internal static DateOnly LatestDue(DateTimeOffset nowUtc) => DateOnly.FromDateTime(nowUtc.UtcDateTime);
}

/// <summary>What the sweep decided about one row.</summary>
/// <param name="Missed">True: mark it missed (and notice its assignees).</param>
/// <param name="ReasonCode">Why not, a stable code counted per run (<see cref="MissDecision"/> codes or a <c>ReadOfficeTimeZone</c> code).</param>
/// <param name="DueDate">The due date read (the miss is decided on it).</param>
/// <param name="LocalToday">The office-local date at the run's instant.</param>
/// <param name="Stamp">Task 405h: a missed row's own rule stamp, from the verified row the miss was decided on.</param>
/// <param name="Unproven">Task 405h: set with <see cref="MissDecision.TaskUnprovenCode"/>: what the review item of the Task needs.</param>
internal sealed record MissVerdict(
    bool Missed, string? ReasonCode, DateOnly? DueDate = null, DateOnly? LocalToday = null, EngineEventStamp? Stamp = null, UnprovenTask? Unproven = null);

/// <summary>Task 405h: an overdue engine Task that is not verified.</summary>
/// <param name="Reason">Why it is not verified (an <see cref="EngineRowSeal"/> reason).</param>
internal sealed record UnprovenTask(string Reason);

/// <summary>
/// The pure per-row decision of the miss sweep (task 411b). Only a verified engine row has a zone (<see cref="EngineEventColumns.ReadOfficeTimeZone"/>;
/// task 405h: <see cref="EngineRowSeal.Verify"/>); any row it gives no zone for is skipped with ITS reason code: no
/// miss, never UTC or the server's zone in its place. One of them is shown to a person: an open engine Task that is overdue by its own stored due date
/// and zone and is not verified (task 405h, <see cref="TaskUnprovenCode"/>). A watch item is never missed here (owner 2026-12-14: counted as
/// <see cref="WatchPendingCode"/>; the watch rule is task 411c's).
/// </summary>
internal static class MissDecision
{
    /// <summary>Open work no longer (Completed, Closed, Pending, ...): read between the query and the decision.</summary>
    internal const string NotOpenWorkCode = "miss.not_open_work";

    /// <summary>A watch item (member key <c>watch</c>): not marked, nothing emitted, counted (owner decision W1: until Q-404-1).</summary>
    internal const string WatchPendingCode = "miss.watch_pending";

    /// <summary>
    /// Task 405c: a renewal period's do-not-pay record Task a person reopened (<see cref="EngineTaskRow.IsDoNotPayRecord"/>): the record of a
    /// decision, never a live renewal deadline, so it never becomes a miss. Decided here and not in <see cref="MissQuery.Page"/>, because the query
    /// cannot check that the intent key binds the member key; such rows are few, and the run's cursor passes them.
    /// </summary>
    internal const string DoNotPayRecordCode = "miss.do_not_pay_record";

    /// <summary>No due date (cleared since the query).</summary>
    internal const string NoDueDateCode = "miss.no_due_date";

    /// <summary>Due today or later in its office's local date: not missed yet.</summary>
    internal const string NotYetDueCode = "miss.not_yet_due";

    /// <summary>
    /// Task 405h (uac-r2, 2026-12-24): the row says it is an engine Task, is open work and is overdue by its own stored due date and zone, and it is not
    /// verified. It is not marked; a person is shown it once, and the people assigned to it are told (<see cref="MissSweepService"/>).
    /// </summary>
    internal const string TaskUnprovenCode = "miss.task_unproven";

    /// <summary>
    /// Task 405ac: the review item's code while none of the people assigned to that Task can be told: nobody is assigned, or no assignee is a person who can
    /// read the Task. Never the code of a read that failed.
    /// </summary>
    internal const string TaskUnprovenNobodyToldCode = "miss.task_unproven.nobody_told";

    /// <summary>
    /// What a person is told for <see cref="TaskUnprovenCode"/>. Review items hold codes only and nothing shows their words yet, so the words are kept
    /// beside the code (as <see cref="SourceDeletedAction.SourceLinkEmptyDetail"/>).
    /// </summary>
    internal const string TaskUnprovenDetail =
        "This Task appears to be overdue, but its record could not be verified, so it was not marked Date passed. Open the Task and check it. " +
        "This item stays when the Task is verified later; the Task is then handled as any other.";

    /// <summary>What a person is told for <see cref="TaskUnprovenNobodyToldCode"/>.</summary>
    internal const string TaskUnprovenNobodyToldDetail =
        "Nobody assigned to this Task could be told about it: it has no assignee, or no assignee who can be notified and can open it. Assign a person who can. " + TaskUnprovenDetail;

    /// <summary>The decision for <paramref name="row"/> at <paramref name="now"/>, trusting the zone only through <see cref="EngineEventColumns.ReadOfficeTimeZone"/>.</summary>
    internal static MissVerdict Decide(Entity row, Guid app, Instant now)
    {
        ArgumentNullException.ThrowIfNull(row);

        var zone = EngineEventColumns.ReadOfficeTimeZone(row, app);
        var check = EngineRowSeal.Verify(row, app);
        if (check.Verified is null && OverdueUnproven(row, row.GetAttributeValue<string>(EngineEventColumns.OfficeTimeZone), check.Reason!, now) is { } dates)
        {
            return new MissVerdict(false, TaskUnprovenCode, dates.Due, dates.Today,
                Unproven: new UnprovenTask(check.Reason!));
        }

        if (zone.Zone is not { } office || check.Verified is not { } own)
            return new MissVerdict(false, zone.ReasonCode);

        if (!EngineTaskRow.IsOpenWork(row))
            return new MissVerdict(false, NotOpenWorkCode);
        if (string.Equals(own.MemberKey, EngineEventWriter.WatchMemberKey, StringComparison.Ordinal))
            return new MissVerdict(false, WatchPendingCode);
        if (EngineTaskRow.IsDoNotPayRecord(own, own.SourceActionId))
            return new MissVerdict(false, DoNotPayRecordCode);
        if (row.GetAttributeValue<DateTime?>(EventStateColumns.DueDate) is not { } stored)
            return new MissVerdict(false, NoDueDateCode);

        var (due, today) = DatesOf(stored, office, now);
        return due < today
            ? new MissVerdict(true, null, due, today, own.Stamp)
            : new MissVerdict(false, NotYetDueCode, due, today);
    }

    /// <summary>
    /// The dates of a row that is not verified, when a person is to see it (<see cref="TaskUnprovenCode"/>); null otherwise. The values are the row's own as
    /// stored, and choose only whether it is shown. A row another person made, or this application made for one, is a person's Task, whatever it says.
    /// </summary>
    private static (DateOnly Due, DateOnly Today)? OverdueUnproven(Entity row, string? statedZone, string reason, Instant now)
    {
        if (reason == EngineRowSeal.NotAppCreated || !Evaluation.EvaluateActionJobHandler.ClaimsEngine(row) || !EngineTaskRow.IsOpenWork(row)
            || EngineEventColumns.ZoneIdProblem(statedZone) is not null
            || row.GetAttributeValue<DateTime?>(EventStateColumns.DueDate) is not { } stored)
        {
            return null;
        }

        var dates = DatesOf(stored, PinnedTimeZoneData.Zones.GetZoneOrNull(statedZone!)!, now);
        return dates.Due < dates.Today ? dates : null;
    }

    private static (DateOnly Due, DateOnly Today) DatesOf(DateTime stored, DateTimeZone office, Instant now)
    {
        var local = now.InZone(office).Date;
        return (DateOnly.FromDateTime(stored), new DateOnly(local.Year, local.Month, local.Day));
    }
}

/// <summary>The run id of one miss (task 411a): deterministic over (Task, due date), so a repeat of the same miss stamps the same run.</summary>
internal static class MissRunId
{
    internal static Guid For(Guid taskId, DateOnly dueDate)
    {
        if (taskId == Guid.Empty)
            throw new ArgumentException("The Task is required.", nameof(taskId));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"spaarke.rules.miss/1|{taskId:D}|{dueDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    /// <summary>The pass key of the review item of an overdue Task that is not verified (task 405h).</summary>
    internal const string ReviewItemPassKey = "miss-unproven";

    /// <summary>
    /// The run row that holds that review item: from the Task's id alone, never its due date or its right, so every later or parallel sweep finds the one item.
    /// </summary>
    internal static Guid ReviewItemOf(Guid taskId) => Evaluation.RunRecorder.RunIdFor(taskId, Guid.Empty, ReviewItemPassKey);

    /// <summary>
    /// Task 405d: the pass key of the row that says that the people of a notice on a right were told that its date passed. It holds the date: a person may give
    /// the Task another one, and that one is told once too.
    /// </summary>
    internal static string NoticeToldPassKey(DateOnly dueDate) => $"right-notice-told|{dueDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>The run row that is that mark (Completed: they were told).</summary>
    internal static Guid NoticeToldOf(Guid taskId, DateOnly dueDate) => Evaluation.RunRecorder.RunIdFor(taskId, Guid.Empty, NoticeToldPassKey(dueDate));
}
