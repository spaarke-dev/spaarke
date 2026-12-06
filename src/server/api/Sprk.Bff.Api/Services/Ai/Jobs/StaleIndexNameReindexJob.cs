// stale-index-name re-index (GitHub #3492; ADR-036 A1, ADR-052).
//
// Component Justification (CLAUDE.md §11):
//   (1) Existing — every indexing path stamps sprk_searchindexed = true with the index it wrote (ISearchIndexNameResolver), and
//       Send-to-Index re-indexes a document a user picks; DeletedDocumentIndexSweepJob removes the chunks of deleted documents. None
//       looks at a document whose stamp names an index the search no longer reads, and nothing ever writes the flag back to false.
//   (2) Extension — not extended: the deleted-document sweep reads the indexes and deletes chunks; this pass reads Dataverse stamps and
//       queues indexing work, with a different cadence and failure rule. Folding them together would give one job two unrelated jobs.
//       The re-index itself is the existing app-only seam (IPostUploadIndexingEnqueuer → RagIndexingJobHandler), not a new pipeline.
//   (3) Cost of doing nothing — after an index is renamed or replaced, documents stay marked indexed while search never finds them,
//       and nothing shows they need indexing again (77 such documents on DEV, #3492).
//
// Placement (bff-extensions.md): BFF, on the ADR-036 host (ADR-052: short, idempotent, bounded per run; Dataverse reads and writes
// plus Service Bus submits; the indexing work itself runs in the existing queue handler). No endpoint, no package.

using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Scheduling;

namespace Sprk.Bff.Api.Services.Ai.Jobs;

/// <summary>Configuration of <see cref="StaleIndexNameReindexJob"/> (section <c>StaleIndexNameReindex</c>).</summary>
public sealed class StaleIndexNameReindexOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "StaleIndexNameReindex";

    /// <summary>Whether the job runs. Default true (owner decision on #3492): it only re-indexes documents search cannot find.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The most documents one run handles; the rest are handled by later runs. Bounds the indexing cost of one run.</summary>
    public int MaxDocumentsPerRun { get; set; } = 200;
}

/// <summary>
/// Once a day, finds active documents marked indexed under an index name other than the one every indexing path writes and search
/// reads (<see cref="ISearchIndexNameResolver.GetDefaultIndexName"/>), marks each one not indexed, and queues it for indexing again.
/// </summary>
/// <remarks>
/// <para><b>Per document.</b> First the row is marked not indexed (<c>sprk_searchindexed</c> false, <c>sprk_searchindexname</c> and
/// <c>sprk_searchindexcompletedon</c> cleared), then a re-index job is queued through the app-only seam. The indexing job stamps the
/// document indexed again when it succeeds. Marking first matters: a job that finished before the mark would otherwise have its
/// stamp overwritten. A document the seam does not queue (no file, a type that has no text, indexing switched off) or whose job later
/// fails stays visibly not indexed, so it can be sent to the index again by hand; this job does not pick it up again.</para>
/// <para><b>A row marked indexed with no index name</b> is treated the same way: nothing shows which index holds it.</para>
/// <para><b>Each job has its own idempotency key</b> (the per-item key with this run's id appended), so an earlier index of the same
/// file within the queue's 7-day memory does not make the re-index a no-op.</para>
/// <para><b>ADR-036 A1.</b> Registered through <c>AddScheduledJob</c> (rule 6); one dispatch per tick under the host's lease (rule 1);
/// one heartbeat per attempt (rule 5). Rule 3, idempotency: a handled document no longer matches the query, so a re-run, a retried
/// attempt or a manual "Run Now" only handles what is still stale, and a run with nothing stale writes nothing. Rule 4, retry: it
/// THROWS when Dataverse cannot be read, when every mark failed, or when a job could not be queued (that document's stamp is put back
/// first, so the retry finds it again); a single failed mark is counted and left for the next run.</para>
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
            counts.SkippedReason = "disabled";
            LogHeartbeat(context, counts);
            return Skipped(started, counts);
        }

        var tenantId = _configuration["TENANT_ID"] ?? _configuration["AzureAd:TenantId"];
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            counts.SkippedReason = "no-tenant-configured";
            LogHeartbeat(context, counts);
            return Skipped(started, counts);
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var services = scope.ServiceProvider;

            // AI search is registered only when AI is on; without it nothing can be indexed, so nothing is marked either.
            if (services.GetService<IKnowledgeDeploymentService>() is null)
            {
                counts.SkippedReason = "ai-search-unavailable";
                LogHeartbeat(context, counts);
                return Skipped(started, counts);
            }

            var currentIndex = services.GetRequiredService<ISearchIndexNameResolver>().GetDefaultIndexName();
            var entities = services.GetRequiredService<IGenericEntityService>();
            var enqueuer = services.GetRequiredService<IPostUploadIndexingEnqueuer>();

            var max = Math.Max(1, options.MaxDocumentsPerRun);
            var stale = await ReadStaleDocumentsAsync(entities, currentIndex, max, cancellationToken).ConfigureAwait(false);
            counts.StaleFound = stale.Entities.Count;

            // A top-N read says nothing about the rest; a full page means there may be more, which the next run handles.
            counts.MoreRemaining = stale.Entities.Count >= max;

            foreach (var row in stale.Entities)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await HandleAsync(row, entities, enqueuer, tenantId, context, counts, cancellationToken).ConfigureAwait(false);
            }

            if (counts.StaleFound > 0 && counts.MarkFaults == counts.StaleFound)
            {
                throw new InvalidOperationException(
                    $"The stale-index re-index could not mark any of the {counts.StaleFound} documents it found; the host retries the run.");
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
            counts.MarkFaults > 0 ? $"{counts.MarkFaults} of {counts.StaleFound} documents could not be marked and are handled by the next run." : null,
            counts.Requeued + counts.NotQueued,
            _timeProvider.GetElapsedTime(started),
            Serialize(counts));
    }

    /// <summary>
    /// Active documents marked indexed whose index name is not the current one, or is empty. The empty case is its own condition:
    /// Dataverse's "not equal" never matches an empty column. Oldest first, at most <paramref name="max"/>.
    /// </summary>
    private static Task<EntityCollection> ReadStaleDocumentsAsync(IGenericEntityService entities, string currentIndex, int max, CancellationToken ct)
    {
        var query = new QueryExpression(DocumentTable)
        {
            ColumnSet = new ColumnSet(IndexNameColumn, CompletedOnColumn, DriveIdColumn, ItemIdColumn, FileNameColumn, FileSizeColumn, MimeTypeColumn),
            TopCount = max,
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition(IndexedColumn, ConditionOperator.Equal, true);

        var name = new FilterExpression(LogicalOperator.Or);
        name.AddCondition(IndexNameColumn, ConditionOperator.NotEqual, currentIndex);
        name.AddCondition(IndexNameColumn, ConditionOperator.Null);
        query.Criteria.AddFilter(name);
        query.AddOrder("createdon", OrderType.Ascending);
        return entities.RetrieveMultipleAsync(query, ct);
    }

    private async Task HandleAsync(
        Entity row,
        IGenericEntityService entities,
        IPostUploadIndexingEnqueuer enqueuer,
        string tenantId,
        JobRunContext context,
        RunCounts counts,
        CancellationToken ct)
    {
        var staleName = row.GetAttributeValue<string>(IndexNameColumn);
        var completedOn = row.Contains(CompletedOnColumn) ? row[CompletedOnColumn] : null;

        // Mark first (see the class remarks): from here on the row says what is true — this document is not in the index search reads.
        try
        {
            await entities.UpdateAsync(DocumentTable, row.Id, new Dictionary<string, object>
            {
                [IndexedColumn] = false,
                [IndexNameColumn] = DBNull.Value,
                [CompletedOnColumn] = DBNull.Value,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            counts.MarkFaults++;
            _logger.LogWarning(ex, "Stale-index re-index: document {DocumentId} could not be marked not indexed; the next run tries again.", row.Id);
            return;
        }

        var request = new PostUploadIndexingRequest(
            TenantId: tenantId,
            DriveId: row.GetAttributeValue<string>(DriveIdColumn) ?? string.Empty,
            ItemId: row.GetAttributeValue<string>(ItemIdColumn) ?? string.Empty,
            FileName: row.GetAttributeValue<string>(FileNameColumn) ?? string.Empty,
            FileSizeBytes: row.Contains(FileSizeColumn) && row[FileSizeColumn] is int size ? size : null,
            ContentType: row.GetAttributeValue<string>(MimeTypeColumn),
            DocumentId: row.Id.ToString(),
            ParentEntity: null,
            Source: Source,
            CorrelationId: context.CorrelationId,
            VersionDiscriminator: $"stale-index-{context.RunId:N}");

        var result = await enqueuer.EnqueueAppOnlyIfApplicableAsync(request, ct).ConfigureAwait(false);
        if (result.JobSubmitted)
        {
            counts.Requeued++;
            _logger.LogInformation(
                "Stale-index re-index: document {DocumentId} was stamped {StaleIndex}; marked not indexed and queued as job {JobId}.",
                row.Id, staleName ?? "(none)", result.JobId);
            return;
        }

        if (result.SkipReason is not null)
        {
            // Nothing will index it (no file, no text, indexing off): it stays not indexed, which is now what the row says.
            counts.NotQueued++;
            _logger.LogInformation(
                "Stale-index re-index: document {DocumentId} was stamped {StaleIndex}; marked not indexed, not queued ({SkipReason}).",
                row.Id, staleName ?? "(none)", result.SkipReason);
            return;
        }

        // The queue refused the job. Put the stamp back so the next run finds this document again, and stop: the queue is most
        // likely down for every document, so the host retries the whole run.
        counts.QueueFaults++;
        try
        {
            await entities.UpdateAsync(DocumentTable, row.Id, new Dictionary<string, object>
            {
                [IndexedColumn] = true,
                [IndexNameColumn] = (object?)staleName ?? DBNull.Value,
                [CompletedOnColumn] = completedOn ?? DBNull.Value,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // It stays marked not indexed: still true, and it can be sent to the index by hand.
            _logger.LogWarning(ex, "Stale-index re-index: document {DocumentId}'s stamp could not be put back; it stays not indexed.", row.Id);
        }

        throw new InvalidOperationException(
            $"The stale-index re-index could not queue a re-index job ({result.FailureReason}); the host retries the run.");
    }

    // ── result ───────────────────────────────────────────────────────────────────────────────────────────────────

    private JobRunResult Skipped(long started, RunCounts counts) =>
        new(true, null, 0, _timeProvider.GetElapsedTime(started), Serialize(counts), Skipped: true);

    private void LogHeartbeat(JobRunContext context, RunCounts counts) =>
        _logger.LogInformation(
            Heartbeat,
            "Stale index name re-index attempt {Attempt}: failed={Failed} skipped={Skipped} staleFound={Found} moreRemaining={More} "
            + "requeued={Requeued} notQueued={NotQueued} markFaults={MarkFaults} queueFaults={QueueFaults} correlationId={CorrelationId}",
            context.Attempt, counts.Failed, counts.SkippedReason ?? "no", counts.StaleFound, counts.MoreRemaining,
            counts.Requeued, counts.NotQueued, counts.MarkFaults, counts.QueueFaults, context.CorrelationId);

    private static string Serialize(RunCounts counts) => JsonSerializer.Serialize(counts, ResultJsonOptions);

    /// <summary>The run's counts (ResultJson).</summary>
    internal sealed class RunCounts
    {
        public string? SkippedReason { get; set; }
        public bool Failed { get; set; }
        public int StaleFound { get; set; }
        public bool MoreRemaining { get; set; }
        public int Requeued { get; set; }
        public int NotQueued { get; set; }
        public int MarkFaults { get; set; }
        public int QueueFaults { get; set; }
    }
}
