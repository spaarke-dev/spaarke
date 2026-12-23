using System.Security.Cryptography;
using System.Text;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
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
    internal static IReadOnlyList<string> Columns { get; } =
    [
        EngineEventColumns.Source, .. EngineEventColumns.RequiredStamps, .. EngineTaskRow.CreatorColumns, EngineEventColumns.OfficeTimeZone,
        EventStateColumns.StatusCode, EventStateColumns.StateCode, EventStateColumns.DueDate, EngineEventColumns.ConfirmationState,
        EngineEventColumns.MemberKey, .. SlotColumns, EngineEventColumns.SourceAction, EngineEventColumns.IntentKey,
    ];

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
internal sealed record MissVerdict(bool Missed, string? ReasonCode, DateOnly? DueDate = null, DateOnly? LocalToday = null);

/// <summary>
/// The pure per-row decision of the miss sweep (task 411b). Only an engine-stamped row this application created for nobody has a zone
/// (<see cref="EngineEventColumns.ReadOfficeTimeZone"/>, the K3 trust rule); any row it gives no zone for is skipped with ITS reason code: no
/// miss, never UTC or the server's zone in its place. A watch item is never missed here (owner 2026-12-14: counted as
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

    /// <summary>The decision for <paramref name="row"/> at <paramref name="now"/>, trusting the zone only through <see cref="EngineEventColumns.ReadOfficeTimeZone"/>.</summary>
    internal static MissVerdict Decide(Entity row, Guid app, Instant now)
    {
        ArgumentNullException.ThrowIfNull(row);

        var zone = EngineEventColumns.ReadOfficeTimeZone(row, app);
        if (zone.Zone is not { } office)
            return new MissVerdict(false, zone.ReasonCode);

        if (!EngineTaskRow.IsOpenWork(row))
            return new MissVerdict(false, NotOpenWorkCode);
        if (string.Equals(row.GetAttributeValue<string>(EngineEventColumns.MemberKey), EngineEventWriter.WatchMemberKey, StringComparison.Ordinal))
            return new MissVerdict(false, WatchPendingCode);
        if (EngineTaskRow.IsDoNotPayRecord(row, row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id))
            return new MissVerdict(false, DoNotPayRecordCode);
        if (row.GetAttributeValue<DateTime?>(EventStateColumns.DueDate) is not { } stored)
            return new MissVerdict(false, NoDueDateCode);

        var due = DateOnly.FromDateTime(stored);
        var local = now.InZone(office).Date;
        var today = new DateOnly(local.Year, local.Month, local.Day);
        return due < today
            ? new MissVerdict(true, null, due, today)
            : new MissVerdict(false, NotYetDueCode, due, today);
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
}
