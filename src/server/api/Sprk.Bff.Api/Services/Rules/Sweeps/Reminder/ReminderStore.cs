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

    internal const int KindOverride = 100000000;
    internal const int KindSnooze = 100000001;
    internal const int KindSuppress = 100000002;
    internal const int ChannelInApp = 100000000;

    internal const string OwnerUnresolvedCode = "reminder.log.owner_unresolved";
    internal const string TableMissingCode = "reminder.table_missing";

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
                ModifiedOnColumn),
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
        var owner = await _owners.ResolveOwnerAsync(OwnerQuestionOf(), ct).ConfigureAwait(false);
        if (!owner.IsOwned)
            return false;

        var row = new Entity(Table)
        {
            [NameColumn] = $"{task:D}|{offset}|{due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
            [EventColumn] = new EntityReference(EngineEventColumns.Table, task),
            [OffsetColumn] = offset,
            [DueDateColumn] = due.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            [RecipientKeyColumn] = ReminderResolver.AllKey,
            [DeliveredOnColumn] = now.UtcDateTime,
            [DeliveryJobIdColumn] = jobId.ToString("D"),
            [ChannelColumn] = new OptionSetValue(ChannelInApp),
        };
        owner.ApplyTo(row);
        try
        {
            await _dataverse.CreateAsync(row, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (DataverseServiceClientImpl.IsAlternateKeyDuplicate(ex) || OutboxService.IsDuplicateRow(ex))
        {
            // Another run logged it first: the unique key holds one row per reminder (this row has no id of its own, so it is the KEY that clashes).
        }

        return true;
    }

    /// <summary>Records the delivery on the person's own snooze row. A snooze set again meanwhile has a later time, so it is still due then.</summary>
    internal Task MarkSnoozeDeliveredAsync(Guid row, Guid jobId, DateTimeOffset now, CancellationToken ct) =>
        _dataverse.UpdateAsync(Table, row, new Dictionary<string, object>
        {
            [DeliveredOnColumn] = now.UtcDateTime,
            [DeliveryJobIdColumn] = jobId.ToString("D"),
            [ChannelColumn] = new OptionSetValue(ChannelInApp),
        }, ct);

    /// <summary>
    /// Ends a snooze whose person may not be told now (no access, no longer a recipient, disabled): the row is made inactive, so the reminder
    /// itself judges that person again and can fall back. Marked delivered instead, it would silence the reminder for everyone.
    /// </summary>
    internal Task EndSnoozeAsync(Guid row, CancellationToken ct) =>
        _dataverse.UpdateAsync(Table, row, new Dictionary<string, object>
        {
            [EventStateColumns.StateCode] = new OptionSetValue(StateInactive),
            [EventStateColumns.StatusCode] = new OptionSetValue(StatusInactive),
        }, ct);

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
            Utc(row, SnoozeUntilColumn), Utc(row, DeliveredOnColumn), Utc(row, ModifiedOnColumn) ?? DateTimeOffset.MinValue);
    }

    private static DateTimeOffset? Utc(Entity row, string column) =>
        row.GetAttributeValue<DateTime?>(column) is { } value ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)) : null;
}
