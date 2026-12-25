using System.Data;
using System.Globalization;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;

/// <summary>The reminder table is not in this environment. Its own type, so the run and the job report the code and not only a type name.</summary>
internal sealed class ReminderTableMissingException(Exception inner) : Exception(ReminderStore.TableMissingCode, inner);

/// <summary>What a person asked for one reminder of one Task (task 412's follow-up #4473). <paramref name="Key"/>: the person's id for a snooze, else <see cref="ReminderResolver.TaskKey"/>.</summary>
internal sealed record ReminderRequestRow(
    Guid TaskId, string Offset, DateOnly DueDate, string Key, int Kind, DateTimeOffset? SnoozeUntil, string? RecipientRole, Guid Person);

/// <summary>What came of writing a <see cref="ReminderRequestRow"/>.</summary>
internal enum ReminderWriteOutcome
{
    Written,

    /// <summary>No owner resolves for a new row; nothing was written.</summary>
    OwnerUnresolved,

    /// <summary>The row kept changing, or its key is held by a row this application did not write; nothing was written.</summary>
    Contended,
}

/// <summary>
/// spaarke-rules-engine-r1 task 412: the one reader and writer of <c>sprk_docketreminder</c> (docs/data-model/sprk_docketreminder.md). Ids,
/// codes and dates only (ADR-015).
/// </summary>
internal sealed class ReminderStore
{
    /// <summary>A literal, so the census scanners see which table this file creates.</summary>
    internal const string Table = "sprk_docketreminder";

    internal const string IdColumn = "sprk_docketreminderid";
    internal const string NameColumn = "sprk_name";
    internal const string EventColumn = "sprk_event";
    internal const string OffsetColumn = "sprk_offset";
    internal const string DueDateColumn = "sprk_duedate";
    internal const string RecipientKeyColumn = "sprk_recipientkey";
    internal const string KindColumn = "sprk_kind";
    internal const string RecipientRoleColumn = "sprk_recipientrole";
    internal const string SnoozeUntilColumn = "sprk_snoozeuntil";
    internal const string DeliveredOnColumn = "sprk_deliveredon";
    internal const string DeliveryJobIdColumn = "sprk_deliveryjobid";
    internal const string ChannelColumn = "sprk_channel";
    internal const string ModifiedOnColumn = "modifiedon";
    internal const string VersionColumn = "versionnumber";

    internal const int KindOverride = 100000000;
    internal const int KindSnooze = 100000001;
    internal const int KindSuppress = 100000002;
    internal const int ChannelInApp = 100000000;

    internal const string OwnerUnresolvedCode = "reminder.log.owner_unresolved";
    internal const string TableMissingCode = "reminder.table_missing";

    internal const string VersionUnknownCode = "reminder.row_version_unknown";

    /// <summary>How often a person's request is tried again when its row changes under it. The last request wins.</summary>
    private const int MaxRequestAttempts = 3;

    private const int StateActive = 0;
    private const int StatusActive = 1;
    private const int StateInactive = 1;
    private const int StatusInactive = 2;

    /// <summary>Dataverse QueryBuilderNoEntity (0x80041102): the queried table does not exist.</summary>
    private const int NoEntityErrorCode = unchecked((int)0x80041102);

    /// <summary>
    /// This many rows or more is never a complete answer (a missing Suppress or log row would send): the Tasks are read again in two halves, and
    /// one Task alone with this many rows is a fault.
    /// </summary>
    internal const int MaxRows = 5000;

    private readonly IGenericEntityService _dataverse;
    private readonly IRecordOwnershipResolver _owners;

    public ReminderStore(IGenericEntityService dataverse, IRecordOwnershipResolver owners)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _owners = owners ?? throw new ArgumentNullException(nameof(owners));
    }

    /// <summary>The rows of these Tasks that this application wrote; no other row is trusted.</summary>
    internal async Task<IReadOnlyList<ReminderRow>> ReadAsync(IReadOnlyCollection<Guid> tasks, Guid app, CancellationToken ct)
    {
        if (tasks.Count == 0)
            return [];
        var query = new QueryExpression(Table)
        {
            ColumnSet = new ColumnSet(
                EventColumn, OffsetColumn, DueDateColumn, RecipientKeyColumn, KindColumn, RecipientRoleColumn, SnoozeUntilColumn, DeliveredOnColumn,
                ModifiedOnColumn, VersionColumn),
            TopCount = MaxRows,
        };
        query.Criteria.AddCondition(EventColumn, ConditionOperator.In, tasks.Cast<object>().ToArray());
        query.Criteria.AddCondition(RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(EventStateColumns.StateCode, ConditionOperator.Equal, 0);
        EntityCollection? answer;
        try
        {
            answer = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTableMissing(ex))
        {
            throw new ReminderTableMissingException(ex);
        }

        var rows = answer?.Entities ?? throw new InvalidOperationException("The reminder row read returned no collection.");
        if (rows.Count >= MaxRows)
        {
            if (tasks.Count == 1)
                throw new InvalidOperationException("reminder.rows.too_many: the reminder rows of one Task could not all be read; nothing is decided.");
            var half = tasks.Count / 2;
            return [.. await ReadAsync([.. tasks.Take(half)], app, ct).ConfigureAwait(false),
                .. await ReadAsync([.. tasks.Skip(half)], app, ct).ConfigureAwait(false)];
        }

        return rows.Select(Of).OfType<ReminderRow>().ToList();
    }

    /// <summary>
    /// Records that the reminder was delivered: one create-only row per (Task, offset, due date). True when this call or an earlier one wrote it;
    /// false when no owner resolves (nothing is written; the outbox row ids still stop a second notice).
    /// </summary>
    internal async Task<bool> LogDeliveredAsync(Guid task, string offset, DateOnly due, Guid jobId, DateTimeOffset now, CancellationToken ct)
    {
        // Refused by the unique key: another run logged it first.
        return await CreateAsync(task, offset, due, ReminderResolver.AllKey, new Dictionary<string, object>
        {
            [DeliveredOnColumn] = now.UtcDateTime,
            [DeliveryJobIdColumn] = jobId.ToString("D"),
            [ChannelColumn] = new OptionSetValue(ChannelInApp),
        }, ct).ConfigureAwait(false) != RowCreate.NoOwner;
    }

    /// <summary>
    /// Writes what a person asked: creates the row of this key, or changes the one that holds it, an ended (inactive) snooze included. A changed
    /// row is active again and carries no delivery, so what an earlier delivery left never settles the new request. Conditional on the version
    /// read, and read again when another write came between; the last request wins.
    /// </summary>
    internal async Task<ReminderWriteOutcome> SetAsync(ReminderRequestRow request, Guid app, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        for (var attempt = 0; attempt < MaxRequestAttempts; attempt++)
        {
            if (await FindAsync(request, app, ct).ConfigureAwait(false) is not { } stored)
            {
                var created = await CreateAsync(request.TaskId, request.Offset, request.DueDate, request.Key, Asked(clear: false), ct).ConfigureAwait(false);
                if (created == RowCreate.KeyTaken)
                    continue;
                return created == RowCreate.Created ? ReminderWriteOutcome.Written : ReminderWriteOutcome.OwnerUnresolved;
            }

            var fields = Asked(clear: true);
            fields[EventStateColumns.StateCode] = new OptionSetValue(StateActive);
            fields[EventStateColumns.StatusCode] = new OptionSetValue(StatusActive);
            fields[DeliveredOnColumn] = DBNull.Value;
            fields[DeliveryJobIdColumn] = DBNull.Value;
            fields[ChannelColumn] = DBNull.Value;
            if (await UpdateIfUnchangedAsync(stored.Id, stored.Version, fields, ct).ConfigureAwait(false))
                return ReminderWriteOutcome.Written;
        }

        return ReminderWriteOutcome.Contended;

        Dictionary<string, object> Asked(bool clear)
        {
            var fields = new Dictionary<string, object>
            {
                [KindColumn] = new OptionSetValue(request.Kind),
                [RecordCreatorPersonColumn.LogicalName] = new EntityReference(RecordCreatorPersonColumn.TargetEntity, request.Person),
            };
            if (request.SnoozeUntil is { } until)
                fields[SnoozeUntilColumn] = until.UtcDateTime;
            else if (clear)
                fields[SnoozeUntilColumn] = DBNull.Value;
            if (request.RecipientRole is { } role)
                fields[RecipientRoleColumn] = role;
            else if (clear)
                fields[RecipientRoleColumn] = DBNull.Value;
            return fields;
        }
    }

    /// <summary>
    /// Records the delivery on the person's own snooze row, unless the row changed since <paramref name="version"/> was read: the person snoozed
    /// again while the delivery ran, and that new snooze must stay due. False: nothing was written.
    /// </summary>
    internal Task<bool> MarkSnoozeDeliveredAsync(Guid row, string? version, Guid jobId, DateTimeOffset now, CancellationToken ct) =>
        UpdateIfUnchangedAsync(row, version, new Dictionary<string, object>
        {
            [DeliveredOnColumn] = now.UtcDateTime,
            [DeliveryJobIdColumn] = jobId.ToString("D"),
            [ChannelColumn] = new OptionSetValue(ChannelInApp),
        }, ct);

    /// <summary>
    /// Ends a snooze whose person may not be told now (no access, no longer a recipient, disabled): the row is made inactive, so the reminder
    /// itself judges that person again and can fall back. Marked delivered instead, it would silence the reminder for everyone. As
    /// <see cref="MarkSnoozeDeliveredAsync"/>, a row changed since <paramref name="version"/> was read is left as it is (false).
    /// </summary>
    internal Task<bool> EndSnoozeAsync(Guid row, string? version, CancellationToken ct) =>
        UpdateIfUnchangedAsync(row, version, new Dictionary<string, object>
        {
            [EventStateColumns.StateCode] = new OptionSetValue(StateInactive),
            [EventStateColumns.StatusCode] = new OptionSetValue(StatusInactive),
        }, ct);

    private enum RowCreate
    {
        Created,
        KeyTaken,
        NoOwner,
    }

    private async Task<RowCreate> CreateAsync(Guid task, string offset, DateOnly due, string key, Dictionary<string, object> columns, CancellationToken ct)
    {
        var owner = await _owners.ResolveOwnerAsync(OwnerQuestionOf(), ct).ConfigureAwait(false);
        if (!owner.IsOwned)
            return RowCreate.NoOwner;

        var row = new Entity(Table)
        {
            [NameColumn] = $"{task:D}|{offset}|{due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
            [EventColumn] = new EntityReference(EngineEventColumns.Table, task),
            [OffsetColumn] = offset,
            [DueDateColumn] = due.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            [RecipientKeyColumn] = key,
        };
        foreach (var (column, value) in columns)
            row[column] = value;
        owner.ApplyTo(row);
        try
        {
            await _dataverse.CreateAsync(row, ct).ConfigureAwait(false);
            return RowCreate.Created;
        }
        catch (Exception ex) when (DataverseServiceClientImpl.IsAlternateKeyDuplicate(ex) || OutboxService.IsDuplicateRow(ex))
        {
            return RowCreate.KeyTaken; // The row has no id of its own, so it is the unique KEY that clashes.
        }
    }

    /// <summary>The row that holds this key, active or not, if this application wrote it.</summary>
    private async Task<(Guid Id, string? Version)?> FindAsync(ReminderRequestRow request, Guid app, CancellationToken ct)
    {
        var query = new QueryExpression(Table) { ColumnSet = new ColumnSet(VersionColumn), TopCount = 1 };
        query.Criteria.AddCondition(EventColumn, ConditionOperator.Equal, request.TaskId);
        query.Criteria.AddCondition(OffsetColumn, ConditionOperator.Equal, request.Offset);
        query.Criteria.AddCondition(DueDateColumn, ConditionOperator.On, request.DueDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified));
        query.Criteria.AddCondition(RecipientKeyColumn, ConditionOperator.Equal, request.Key);
        query.Criteria.AddCondition(RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
        var rows = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities
                   ?? throw new InvalidOperationException("The reminder row read returned no collection.");
        return rows.Count == 0 ? null : (rows[0].Id, VersionOf(rows[0]));
    }

    private async Task<bool> UpdateIfUnchangedAsync(Guid row, string? version, Dictionary<string, object> fields, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(version))
            throw new InvalidOperationException(VersionUnknownCode); // Never an unconditional write instead.
        try
        {
            await _dataverse.UpdateIfRowVersionMatchesAsync(Table, row, version, fields, ct).ConfigureAwait(false);
            return true;
        }
        catch (DBConcurrencyException)
        {
            return false;
        }
    }

    private static string? VersionOf(Entity row) =>
        row.RowVersion ?? row.GetAttributeValue<long?>(VersionColumn)?.ToString(CultureInfo.InvariantCulture);

    private static bool IsTableMissing(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is FaultException<OrganizationServiceFault> { Detail.ErrorCode: NoEntityErrorCode })
                return true;
        }

        return false;
    }

    /// <summary>The ONE owner question of this table: the customer's restricted-content owner team (uac-r2 ruling 2026-12-22).</summary>
    internal static RecordOwnershipContext OwnerQuestionOf() => RecordOwnershipContext.ForRulesReminder();

    private static ReminderRow? Of(Entity row)
    {
        if (row.GetAttributeValue<EntityReference>(EventColumn)?.Id is not { } task || row.GetAttributeValue<string>(OffsetColumn) is not { } offset
            || row.GetAttributeValue<DateTime?>(DueDateColumn) is not { } due || row.GetAttributeValue<string>(RecipientKeyColumn) is not { } key)
        {
            return null; // The four key columns are SystemRequired, so no stored row lacks one.
        }

        var kind = row.GetAttributeValue<OptionSetValue>(KindColumn)?.Value switch
        {
            null => ReminderRowKind.Log,
            KindOverride => ReminderRowKind.Override,
            KindSnooze => ReminderRowKind.Snooze,
            KindSuppress => ReminderRowKind.Suppress,
            _ => ReminderRowKind.Unknown,
        };
        return new ReminderRow(
            row.Id, task, kind, offset, DateOnly.FromDateTime(due), key, row.GetAttributeValue<string>(RecipientRoleColumn),
            Utc(row, SnoozeUntilColumn), Utc(row, DeliveredOnColumn), Utc(row, ModifiedOnColumn) ?? DateTimeOffset.MinValue, VersionOf(row));
    }

    private static DateTimeOffset? Utc(Entity row, string column) =>
        row.GetAttributeValue<DateTime?>(column) is { } value ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)) : null;
}
