// stale-index-name re-index (GitHub #3492; ADR-036 A1, ADR-052).
//
// Component Justification (CLAUDE.md §11):
//   (1) Existing — every indexing path stamps sprk_searchindexed = true with the index it wrote (ISearchIndexNameResolver), and
//       Send-to-Index re-indexes a document a user picks; DeletedDocumentIndexSweepJob removes the chunks of deleted documents;
//       BulkRagIndexingJobHandler (admin route) and ScheduledRagIndexingService (off by default) select documents by
//       sprk_ragindexedon, never by the index a document is stamped with. None looks at a document whose stamp names an index the
//       search no longer reads, and nothing ever writes the flag back to false.
//   (2) Extension — not extended: the deleted-document sweep reads the indexes and deletes chunks of rows that are gone; the bulk
//       handler is an admin-triggered batch over a different selection (and its idempotency skip would turn this re-index into a
//       no-op). This pass reads Dataverse stamps and queues indexing work, with its own cadence and failure rule. The re-index
//       itself is the existing app-only seam (IPostUploadIndexingEnqueuer → RagIndexingJobHandler), and the old chunks are removed
//       with the existing IRagService.DeleteSupersededFileChunksAsync — no new pipeline.
//   (3) Cost of doing nothing — after an index is renamed or replaced, documents stay marked indexed while search never finds them,
//       and nothing shows they need indexing again (77 such documents on DEV, #3492).
//
// Placement (bff-extensions.md): BFF, on the ADR-036 host (ADR-052: short, idempotent, bounded per run; Dataverse reads and writes,
// index deletes and Service Bus submits; the indexing work itself runs in the existing queue handler). No endpoint, no package.

using System.Text.Json;
using Azure;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Exceptions;

namespace Sprk.Bff.Api.Services.Ai.Jobs;

/// <summary>Configuration of <see cref="StaleIndexNameReindexJob"/> (section <c>StaleIndexNameReindex</c>).</summary>
public sealed class StaleIndexNameReindexOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "StaleIndexNameReindex";

    /// <summary>Whether the job runs. Default true (owner decision on #3492): it only re-indexes documents search cannot find.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The most documents one run handles (1 to 5000, Dataverse's top-count limit); the rest are handled by later runs. Bounds the
    /// indexing cost of one run.
    /// </summary>
    public int MaxDocumentsPerRun { get; set; } = 200;
}

/// <summary>
/// Once a day, finds active documents marked indexed under an index name other than the one every indexing path writes and search
/// reads (<see cref="ISearchIndexNameResolver.GetDefaultIndexName"/>), marks each one not indexed, and queues it for indexing again.
/// </summary>
/// <remarks>
/// <para><b>Per document</b>, in this order:</para>
/// <list type="number">
/// <item>The row's stamp is read again: a document indexed again since the listing (Send-to-Index, a new version) is left alone.</item>
/// <item>The document's chunks in the stamped index are removed (<see cref="IRagService.DeleteSupersededFileChunksAsync"/>, only
/// this document's chunks of its item). The stamp is the only pointer to them: once it is cleared, nothing else would find them. An
/// index the allow-list no longer admits is unreachable for search as well, and one that no longer exists holds nothing, so both are
/// skipped. A removal that fails is logged with the index, document and item, and the repair goes on: search visibility first.</item>
/// <item>The row is marked not indexed (<c>sprk_searchindexed</c> false, <c>sprk_searchindexname</c> and
/// <c>sprk_searchindexcompletedon</c> cleared). Marking before queueing matters: a job that finished before the mark would otherwise
/// have its stamp overwritten.</item>
/// <item>A re-index job is queued through the app-only seam. The indexing job stamps the document indexed again when it succeeds.
/// A document the seam does not queue for a reason of its own (no file, a type that has no text, too large) or whose job later fails
/// stays visibly not indexed, so it can be sent to the index again by hand; this job does not pick it up again.</item>
/// </list>
/// <para><b>Indexing switched off</b> (<c>Indexing:PostUploadEnqueueEnabled</c> false) skips the whole run: nothing would re-index
/// the documents, so none is touched until it is back on.</para>
/// <para><b>A row marked indexed with no index name</b> is treated the same way: nothing shows which index holds it.</para>
/// <para><b>Each job has its own idempotency key</b> (the per-item key with this run's id appended), so an earlier index of the same
/// file within the queue's 7-day memory does not make the re-index a no-op.</para>
/// <para><b>ADR-036 A1.</b> Registered through <c>AddScheduledJob</c> (rule 6); one dispatch per tick under the host's lease (rule 1);
/// one heartbeat per attempt (rule 5). Rule 3, idempotency: a handled document no longer matches the query, so a re-run, a retried
/// attempt or a manual "Run Now" only handles what is still stale, and a run with nothing stale writes nothing. Rule 4, retry: it
/// THROWS when Dataverse cannot be read, when every document failed to be read back or marked, or when a job could not be queued
/// (that document's stamp is put back first, whatever the run's cancellation, so the retry finds it again); a single failed read
/// back or mark is counted and left for the next run.</para>
/// </remarks>
public sealed class StaleIndexNameReindexJob : IScheduledJob
{
    public const string JobIdConstant = "stale-index-name-reindex";

    /// <summary>Once a day, off the hour.</summary>
    internal const string DefaultCronSchedule = "50 2 * * *";

    /// <summary>The <c>Source</c> the queued jobs carry (telemetry and logs).</summary>
    internal const string Source = "StaleIndexNameReindex";

    /// <summary>The per-attempt heartbeat.</summary>
    public static readonly EventId Heartbeat = new(9492, "StaleIndexNameReindexHeartbeat");

    /// <summary>Dataverse's top-count limit.</summary>
    private const int MaxTopCount = 5000;

    /// <summary>How long putting a stamp back may take once the run itself has been cancelled.</summary>
    private static readonly TimeSpan RestoreTimeLimit = TimeSpan.FromSeconds(30);

    internal const string DocumentTable = "sprk_document";
    internal const string IndexedColumn = "sprk_searchindexed";
    internal const string IndexNameColumn = "sprk_searchindexname";
    internal const string CompletedOnColumn = "sprk_searchindexcompletedon";
    private const string DriveIdColumn = "sprk_graphdriveid";
    private const string ItemIdColumn = "sprk_graphitemid";
    private const string FileNameColumn = "sprk_filename";
    private const string FileSizeColumn = "sprk_filesize";
    private const string MimeTypeColumn = "sprk_mimetype";

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly IOptionsMonitor<StaleIndexNameReindexOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<StaleIndexNameReindexJob> _logger;

    public StaleIndexNameReindexJob(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        IOptionsMonitor<StaleIndexNameReindexOptions> options,
        TimeProvider timeProvider,
        ILogger<StaleIndexNameReindexJob> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobId => JobIdConstant;

    public string DisplayName => "Stale Index Name Re-index";

    public string Description =>
        "Marks documents stamped with an index search no longer reads as not indexed and queues them for indexing again (GitHub #3492).";

    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _timeProvider.GetTimestamp();
        var counts = new RunCounts();
        var options = _options.CurrentValue;

        if (!options.Enabled)
        {
            return Skip(context, started, counts, "disabled");
        }

        var tenantId = _configuration["TENANT_ID"] ?? _configuration["AzureAd:TenantId"];
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return Skip(context, started, counts, "no-tenant-configured");
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var services = scope.ServiceProvider;

            // AI search is registered only when AI is on; without it nothing can be indexed, so nothing is marked either.
            if (services.GetService<IKnowledgeDeploymentService>() is null)
            {
                return Skip(context, started, counts, "ai-search-unavailable");
            }

            // Indexing switched off: no document would be re-indexed, so none is marked (they would stay "not indexed" for good).
            if (services.GetService<IOptions<PostUploadIndexingOptions>>()?.Value.PostUploadEnqueueEnabled == false)
            {
                return Skip(context, started, counts, "indexing-disabled");
            }

            var work = new Work(
                services.GetRequiredService<IGenericEntityService>(),
                services.GetRequiredService<IPostUploadIndexingEnqueuer>(),
                services.GetService<IRagService>(),
                services.GetRequiredService<ISearchIndexNameResolver>().GetDefaultIndexName(),
                tenantId,
                context,
                counts);

            var max = Math.Clamp(options.MaxDocumentsPerRun, 1, MaxTopCount);
            var stale = await ReadStaleDocumentsAsync(work, max, cancellationToken).ConfigureAwait(false);
            counts.StaleFound = stale.Entities.Count;

            // A top-N read says nothing about the rest; a full page means there may be more, which the next run handles.
            counts.MoreRemaining = stale.Entities.Count >= max;

            foreach (var row in stale.Entities)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await HandleAsync(work, row, cancellationToken).ConfigureAwait(false);
            }

            if (counts.StaleFound > 0 && counts.MarkFaults == counts.StaleFound)
            {
                throw new InvalidOperationException(
                    $"The stale-index re-index could not read back or mark any of the {counts.StaleFound} documents it found; the host retries the run.");
            }
        }
        catch
        {
            counts.Failed = true;
            LogHeartbeat(context, counts);
            throw;
        }

        LogHeartbeat(context, counts);
        return new JobRunResult(
            true,
            counts.MarkFaults > 0 ? $"{counts.MarkFaults} of {counts.StaleFound} documents could not be read back or marked and are handled by the next run." : null,
            counts.Requeued + counts.NotQueued,
            _timeProvider.GetElapsedTime(started),
            Serialize(counts));
    }

    /// <summary>
    /// Active documents marked indexed whose index name is not the current one, or is empty. The empty case is its own condition, so
    /// the query does not depend on how "not equal" treats an empty column. Oldest first, at most <paramref name="max"/>.
    /// </summary>
    private static Task<EntityCollection> ReadStaleDocumentsAsync(Work work, int max, CancellationToken ct)
    {
        var query = new QueryExpression(DocumentTable)
        {
            ColumnSet = new ColumnSet(IndexNameColumn, CompletedOnColumn, DriveIdColumn, ItemIdColumn, FileNameColumn, FileSizeColumn, MimeTypeColumn),
            TopCount = max,
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition(IndexedColumn, ConditionOperator.Equal, true);

        var name = new FilterExpression(LogicalOperator.Or);
        name.AddCondition(IndexNameColumn, ConditionOperator.NotEqual, work.CurrentIndex);
        name.AddCondition(IndexNameColumn, ConditionOperator.Null);
        query.Criteria.AddFilter(name);
        query.AddOrder("createdon", OrderType.Ascending);
        return work.Entities.RetrieveMultipleAsync(query, ct);
    }

    private async Task HandleAsync(Work work, Entity listed, CancellationToken ct)
    {
        var counts = work.Counts;

        // (1) Read the stamp again: the listing may be minutes old by now, and a document indexed again since then is current.
        Entity stamp;
        try
        {
            stamp = await work.Entities.RetrieveAsync(DocumentTable, listed.Id, [IndexedColumn, IndexNameColumn, CompletedOnColumn], ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            counts.MarkFaults++;
            _logger.LogWarning(ex, "Stale-index re-index: document {DocumentId} could not be read back; the next run tries again.", listed.Id);
            return;
        }

        // The same comparison as the listing (whole value, letter case ignored), so a row the listing keeps returning is never
        // skipped here run after run.
        var staleName = stamp.GetAttributeValue<string>(IndexNameColumn);
        if (stamp.GetAttributeValue<bool?>(IndexedColumn) != true
            || string.Equals(staleName, work.CurrentIndex, StringComparison.OrdinalIgnoreCase))
        {
            counts.AlreadyCurrent++;
            return;
        }

        var completedOn = stamp.Contains(CompletedOnColumn) ? stamp[CompletedOnColumn] : null;
        var itemId = listed.GetAttributeValue<string>(ItemIdColumn);

        // (2) Remove this document's chunks from the stamped index while the stamp still points at it.
        await RemoveOldChunksAsync(work, listed.Id, itemId, staleName, ct).ConfigureAwait(false);

        // (3) Mark: from here on the row says what is true — this document is not in the index search reads.
        try
        {
            await work.Entities.UpdateAsync(DocumentTable, listed.Id, new Dictionary<string, object>
            {
                [IndexedColumn] = false,
                [IndexNameColumn] = DBNull.Value,
                [CompletedOnColumn] = DBNull.Value,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            counts.MarkFaults++;
            _logger.LogWarning(ex, "Stale-index re-index: document {DocumentId} could not be marked not indexed; the next run tries again.", listed.Id);
            return;
        }

        // (4) Queue the re-index.
        var request = new PostUploadIndexingRequest(
            TenantId: work.TenantId,
            DriveId: listed.GetAttributeValue<string>(DriveIdColumn) ?? string.Empty,
            ItemId: itemId ?? string.Empty,
            FileName: listed.GetAttributeValue<string>(FileNameColumn) ?? string.Empty,
            FileSizeBytes: listed.Contains(FileSizeColumn) && listed[FileSizeColumn] is int size ? size : null,
            ContentType: listed.GetAttributeValue<string>(MimeTypeColumn),
            DocumentId: listed.Id.ToString(),
            ParentEntity: null,
            Source: Source,
            CorrelationId: work.Context.CorrelationId,
            VersionDiscriminator: $"stale-index-{work.Context.RunId:N}");

        var result = await work.Enqueuer.EnqueueAppOnlyIfApplicableAsync(request, ct).ConfigureAwait(false);
        if (result.JobSubmitted)
        {
            counts.Requeued++;
            _logger.LogInformation(
                "Stale-index re-index: document {DocumentId} was stamped {StaleIndex}; marked not indexed and queued as job {JobId}.",
                listed.Id, staleName ?? "(none)", result.JobId);
            return;
        }

        if (result.SkipReason is not null)
        {
            // A reason of the document's own (no file, no text, too large): nothing will index it, and the row now says so.
            counts.NotQueued++;
            _logger.LogInformation(
                "Stale-index re-index: document {DocumentId} was stamped {StaleIndex}; marked not indexed, not queued ({SkipReason}).",
                listed.Id, staleName ?? "(none)", result.SkipReason);
            return;
        }

        // The queue refused the job (or the run was cancelled while queueing). Put the stamp back so the next run finds this document
        // again — with its own time limit, not the run's token, which may be the reason the queueing failed — and stop: the queue is
        // most likely down for every document, so the host retries the whole run.
        counts.QueueFaults++;
        using (var restoreLimit = new CancellationTokenSource(RestoreTimeLimit, _timeProvider))
        {
            try
            {
                await work.Entities.UpdateAsync(DocumentTable, listed.Id, new Dictionary<string, object>
                {
                    [IndexedColumn] = true,
                    [IndexNameColumn] = (object?)staleName ?? DBNull.Value,
                    [CompletedOnColumn] = completedOn ?? DBNull.Value,
                }, restoreLimit.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // It stays marked not indexed: still true, and it can be sent to the index by hand.
                _logger.LogWarning(ex, "Stale-index re-index: document {DocumentId}'s stamp could not be put back; it stays not indexed.", listed.Id);
            }
        }

        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException(
            $"The stale-index re-index could not queue a re-index job ({result.FailureReason}); the host retries the run.");
    }

    /// <summary>
    /// Removes the document's chunks of its item from the index it is stamped with. Never fails the document: an index the allow-list
    /// does not admit is unreachable for search, one that is gone holds nothing, and any other failure is logged with what an operator
    /// needs to remove them by hand.
    /// </summary>
    private async Task RemoveOldChunksAsync(Work work, Guid documentId, string? itemId, string? staleName, CancellationToken ct)
    {
        if (work.Rag is null || string.IsNullOrWhiteSpace(staleName) || string.IsNullOrWhiteSpace(itemId))
        {
            return;
        }

        try
        {
            work.Counts.OldChunksRemoved += await work.Rag
                .DeleteSupersededFileChunksAsync(work.TenantId, itemId, documentId.ToString("D"), staleName.Trim(), ct)
                .ConfigureAwait(false);
        }
        catch (FeatureDisabledException)
        {
            // AI search is off for this deployment: nothing was indexed here.
        }
        catch (SdapProblemException ex) when (ex.Code == "INDEX_NOT_ALLOWED")
        {
            work.Counts.OldIndexUnreachable++;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            work.Counts.OldIndexUnreachable++;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            work.Counts.OldChunkFaults++;
            _logger.LogWarning(ex,
                "Stale-index re-index: document {DocumentId}'s chunks of item {ItemId} could not be removed from index {StaleIndex}; "
                + "the document is re-indexed anyway and those chunks need removing by hand.", documentId, itemId, staleName);
        }
    }

    // ── result ───────────────────────────────────────────────────────────────────────────────────────────────────

    private JobRunResult Skip(JobRunContext context, long started, RunCounts counts, string reason)
    {
        counts.SkippedReason = reason;
        LogHeartbeat(context, counts);
        return new(true, null, 0, _timeProvider.GetElapsedTime(started), Serialize(counts), Skipped: true);
    }

    private void LogHeartbeat(JobRunContext context, RunCounts counts) =>
        _logger.LogInformation(
            Heartbeat,
            "Stale index name re-index attempt {Attempt}: failed={Failed} skipped={Skipped} staleFound={Found} moreRemaining={More} "
            + "alreadyCurrent={AlreadyCurrent} requeued={Requeued} notQueued={NotQueued} markFaults={MarkFaults} queueFaults={QueueFaults} "
            + "oldChunksRemoved={OldChunks} oldIndexUnreachable={Unreachable} oldChunkFaults={OldChunkFaults} correlationId={CorrelationId}",
            context.Attempt, counts.Failed, counts.SkippedReason ?? "no", counts.StaleFound, counts.MoreRemaining,
            counts.AlreadyCurrent, counts.Requeued, counts.NotQueued, counts.MarkFaults, counts.QueueFaults,
            counts.OldChunksRemoved, counts.OldIndexUnreachable, counts.OldChunkFaults, context.CorrelationId);

    private static string Serialize(RunCounts counts) => JsonSerializer.Serialize(counts, ResultJsonOptions);

    /// <summary>What one run works with.</summary>
    private sealed record Work(
        IGenericEntityService Entities,
        IPostUploadIndexingEnqueuer Enqueuer,
        IRagService? Rag,
        string CurrentIndex,
        string TenantId,
        JobRunContext Context,
        RunCounts Counts);

    /// <summary>The run's counts (ResultJson).</summary>
    internal sealed class RunCounts
    {
        public string? SkippedReason { get; set; }
        public bool Failed { get; set; }
        public int StaleFound { get; set; }
        public bool MoreRemaining { get; set; }
        public int AlreadyCurrent { get; set; }
        public int Requeued { get; set; }
        public int NotQueued { get; set; }
        public int MarkFaults { get; set; }
        public int QueueFaults { get; set; }
        public int OldChunksRemoved { get; set; }
        public int OldIndexUnreachable { get; set; }
        public int OldChunkFaults { get; set; }
    }
}
