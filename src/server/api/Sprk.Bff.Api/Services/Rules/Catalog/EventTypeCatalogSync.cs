using System.Buffers;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Catalog;

/// <summary>
/// Keeps <c>sprk_eventtype_ref</c> in step with the applied rules release's catalog (spaarke-rules-engine-r1 task 301, FR-06, FR-15):
/// every Action type and Task type of the release has a row keyed by its CODE (and kind), never by its label (design 6.7), so a label
/// can be edited without breaking identity. Runs after each import through <see cref="IReleaseImportedHandler"/> (task 210's seam).
/// </summary>
/// <remarks>
/// <para><b>Rules</b> (decided in <see cref="EventTypeSyncPlanner"/>, pure and tested over data). The code of an existing row is never
/// written. A row is never deleted: a code the catalog dropped is deactivated and marked with the release that dropped it, and
/// reactivated if the code returns. A label change keeps the row id and follows into <c>sprk_name</c> only while the name still equals the
/// catalog label last synced (a firm's rename is not overwritten). Syncing the same catalog again writes nothing.</para>
/// <para><b>Scale.</b> The full migrated release lists about 1,600 types across all jurisdictions, so nothing here assumes US codes or a
/// small table: the table is read in pages of <see cref="ReadPageSize"/> following the paging cookie, and writes go in transactions of
/// <see cref="WriteBatchSize"/> requests (Dataverse documents 1,000 as the batch bound; a smaller unit keeps one transaction well inside
/// the request time limit). A batch is all-or-nothing, and a failed or timed-out sync is re-run safely: it re-reads the table first, new
/// rows are created under deterministic ids (<c>ReleaseManifestRow.EventTypeIdFor</c>), so two syncs cannot make two rows for one code.</para>
/// <para><b>Failure.</b> A fault of Dataverse (including the schema script of task 301 not yet applied: the columns are missing)
/// throws; the importer counts it in <c>HandlerFailures</c> and the administrator posts the same bundle again. An entry the columns cannot
/// hold (a code over 100 characters, which the catalog schema forbids) is skipped and, after everything else is written, reported by an
/// exception that names counts only.</para>
/// <para><b>Placement and component justification (CLAUDE.md sections 10 and 11).</b> BFF: the sync writes Dataverse as the application
/// identity at import time, and the importer lives here. (1) Existing: <c>sprk_eventtype_ref</c>, maintained by hand; the
/// <c>IReleaseImportedHandler</c> seam. (2) Extension: both are extended (columns plus this one handler); no new table, route, job or
/// package. (3) Cost of doing nothing: catalog codes and the event types in Dataverse drift apart (FR-06).</para>
/// <para><b>Write path (ADR-002).</b> <c>sprk_eventtype_ref</c> is product reference data, not a record under a matter or project: it has
/// no parent to inherit an owner from, and rows are owned by the application identity as provisioning's seeder owns them. No plugin,
/// flow or second writer: this class is the one writer of the six catalog columns.</para>
/// </remarks>
public sealed class EventTypeCatalogSync : IReleaseImportedHandler
{
    /// <summary>Rows per page of the table read (Dataverse's own page ceiling).</summary>
    internal const int ReadPageSize = 5000;

    /// <summary>A guard against a paging loop that never ends: 100 pages is half a million rows.</summary>
    internal const int MaxReadPages = 100;

    /// <summary>Requests per write transaction.</summary>
    internal const int WriteBatchSize = 200;

    private readonly IGenericEntityService _entities;
    private readonly ILogger<EventTypeCatalogSync> _logger;

    public EventTypeCatalogSync(IGenericEntityService entities, ILogger<EventTypeCatalogSync> logger)
    {
        _entities = entities;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task HandleAsync(ReleaseImportedContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        await SyncAsync(context.ReleaseId, context.Content.Catalog, ct).ConfigureAwait(false);
    }

    /// <summary>Syncs <paramref name="catalog"/>, the catalog of the release <paramref name="releaseId"/>, into <c>sprk_eventtype_ref</c>.</summary>
    /// <exception cref="InvalidOperationException">Entries were skipped because the columns cannot hold them (everything else was written).</exception>
    public async Task<EventTypeSyncResult> SyncAsync(string releaseId, CatalogSet catalog, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(releaseId);
        ArgumentNullException.ThrowIfNull(catalog);

        var existing = await ReadExistingAsync(ct).ConfigureAwait(false);
        var plan = EventTypeSyncPlanner.Plan(releaseId, DesiredOf(catalog), existing);

        var batches = 0;
        foreach (var batch in plan.Writes.Chunk(WriteBatchSize))
        {
            await _entities.ExecuteTransactionAsync(batch.Select(ToRequest).ToList(), ct).ConfigureAwait(false);
            batches++;
        }

        var counts = plan.Counts;
        _logger.LogInformation(
            "Rules release {ReleaseId}: event type catalog synced (created {Created}, adopted {Adopted}, updated {Updated}, deactivated {Deactivated}, reactivated {Reactivated}, unchanged {Unchanged}, duplicates {Duplicates}; {Batches} batches)",
            releaseId, counts.Created, counts.Adopted, counts.Updated, counts.Deactivated, counts.Reactivated, counts.Unchanged, counts.Duplicates, batches);

        if (counts.Rejected > 0)
        {
            throw new InvalidOperationException(
                $"{counts.Rejected} catalog entries of release {releaseId} exceed the sprk_eventtype_ref column limits (code {EventTypeColumns.CodeMaxLength}, label {EventTypeColumns.NameMaxLength}, outcomes {EventTypeColumns.OutcomesMaxLength}) or use a code another row already holds (sprk_eventtypecode is an alternate key) and were not written; the other entries were.");
        }

        return counts;
    }

    /// <summary>The catalog's Action types, then its Task types, in catalog order.</summary>
    internal static IReadOnlyList<DesiredEventType> DesiredOf(CatalogSet catalog)
    {
        var desired = new List<DesiredEventType>();
        foreach (var action in catalog.ActionTypes)
        {
            desired.Add(new DesiredEventType(EventTypeCatalogKind.Action, action.Code, action.Label, ContentEnumNames.ToSchemaName(action.Kind), null));
        }

        foreach (var task in catalog.TaskTypes)
        {
            desired.Add(new DesiredEventType(EventTypeCatalogKind.Task, task.Code, task.Label, ContentEnumNames.ToSchemaName(task.Category), OutcomesJson(task)));
        }

        return desired;
    }

    /// <summary>
    /// A Task type's completion outcomes as the column stores them: a JSON array in catalog order, each entry
    /// <c>{"outcome":"Completed","completionAction":"TM.RENEWAL.FILED"}</c> (the action is absent when the outcome starts nothing).
    /// Deterministic, so a re-sync of an unchanged catalog compares equal.
    /// </summary>
    internal static string OutcomesJson(CatalogTaskType task)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var outcome in task.CompletionOutcomes)
            {
                writer.WriteStartObject();
                writer.WriteString("outcome", ContentEnumNames.ToSchemaName(outcome.Outcome));
                if (outcome.CompletionActionCode is { } action)
                {
                    writer.WriteString("completionAction", action);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private async Task<IReadOnlyList<ExistingEventType>> ReadExistingAsync(CancellationToken ct)
    {
        var rows = new List<ExistingEventType>();
        string? cookie = null;
        for (var page = 1; page <= MaxReadPages; page++)
        {
            var query = new QueryExpression(EventTypeColumns.Table)
            {
                ColumnSet = new ColumnSet(EventTypeColumns.ReadColumns),
                PageInfo = new PagingInfo { PageNumber = page, Count = ReadPageSize, PagingCookie = cookie },
            };
            query.AddOrder(EventTypeColumns.Id, OrderType.Ascending);

            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            rows.AddRange(result.Entities.Select(Read));
            if (!result.MoreRecords)
            {
                return rows;
            }

            cookie = result.PagingCookie;
        }

        // Never act on a partial table: a sync that deactivated every code it had not seen would be wrong.
        throw new InvalidOperationException($"sprk_eventtype_ref has more than {MaxReadPages * ReadPageSize} rows; the catalog sync did not read it completely.");
    }

    internal static ExistingEventType Read(Entity row) => new(
        row.Id,
        row.GetAttributeValue<string>(EventTypeColumns.Name),
        row.GetAttributeValue<string>(EventTypeColumns.Code),
        row.GetAttributeValue<OptionSetValue>(EventTypeColumns.Kind)?.Value,
        row.GetAttributeValue<string>(EventTypeColumns.Class),
        row.GetAttributeValue<string>(EventTypeColumns.Outcomes),
        row.GetAttributeValue<string>(EventTypeColumns.CatalogLabel),
        row.GetAttributeValue<string>(EventTypeColumns.ReleaseId),
        row.GetAttributeValue<string>(EventTypeColumns.RemovedIn),
        (row.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0) == 0);

    private static OrganizationRequest ToRequest(EventTypeWrite write)
    {
        var target = new Entity(EventTypeColumns.Table, write.Id);
        foreach (var (column, value) in write.Fields)
        {
            // A create has nothing to clear; an update clears a column by writing null.
            if (value is not null || !write.IsCreate)
            {
                target[column] = value;
            }
        }

        return write.IsCreate ? new CreateRequest { Target = target } : new UpdateRequest { Target = target };
    }
}
