// unindexed-document catch-up (GitHub #3657, spaarke-ai-platform-consolidation-r1 task 043, FR-21; ADR-036 A1, ADR-052).
//
// Component Justification (CLAUDE.md §11):
//   (1) Existing — IPostUploadIndexingEnqueuer queues the app-only RagIndexing job for one document when its producer asks, and
//       RagIndexingJobHandler stamps sprk_searchindexcompletedon when the file is really in the index. StaleIndexNameReindexJob repairs
//       documents marked indexed under a retired index (it selects sprk_searchindexed = true, and it clears the stamp itself).
//       ScheduledRagIndexingService selects by sprk_ragindexedon, submits a bulk job, is a hand-rolled timer (the ADR-052 ratchet's
//       inventory only shrinks) and is off by default; BulkRagIndexingJobHandler is the admin-triggered batch. None selects a document
//       that never got its completion stamp, and a producer that gives up (a refused enqueue, a job that ran out of attempts) repeats
//       nothing.
//   (2) Extension — not extended: the stale-index job's selection (indexed = true) is the opposite state and its repair clears and
//       restores stamps this one never touches; the timer service may not be extended (ADR-052 §1); the bulk handler's idempotency
//       skip would turn a repeat into a no-op. This pass reads Dataverse and queues work through the existing app-only seam, with its
//       own cadence, cap and retry rule.
//   (3) Cost of doing nothing — a document whose post-upload index attempt fails and whose retry job is lost or poisoned stays out of
//       search until a user presses Send to Index; nothing shows which documents those are.
//
// Placement (bff-extensions.md): BFF, on the ADR-036 host (ADR-052: short, idempotent, bounded per run — Dataverse reads, one Dataverse
// stamp and one Service Bus submit per document; the indexing itself runs in the existing queue handler). No endpoint, no package,
// not a durable runner: it holds no run state across deliveries and re-enqueues no job of its own type.

using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;

namespace Sprk.Bff.Api.Services.Ai.Jobs;

/// <summary>Configuration of <see cref="UnindexedDocumentCatchUpJob"/> (section <c>UnindexedDocumentCatchUp</c>).</summary>
public sealed class UnindexedDocumentCatchUpOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "UnindexedDocumentCatchUp";

    /// <summary>
    /// Whether the job is enabled. Default false: it queues an indexing job (embedding and search writes) for every document in this
    /// environment that has no completion stamp, so it is turned on per environment, after the first run's size is known.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>The most indexing jobs one run queues (1 to 1000); later runs handle the rest. Default 50.</summary>
    public int MaxDocumentsPerRun { get; set; } = 50;

    /// <summary>
    /// How old a document must be before it is picked up (5 minutes to 7 days): a document younger than this may still be indexed
    /// by the upload that created it or by that upload's retry. Default 60 minutes.
    /// </summary>
    public int GraceMinutes { get; set; } = 60;

    /// <summary>
    /// How long after a document was queued (<c>sprk_searchindexqueuedon</c>) it may be queued again (1 hour to 30 days). A document
    /// whose job keeps failing is tried once per this period, not once per run. Default 24 hours.
    /// </summary>
    public int RetryAfterHours { get; set; } = 24;
}

/// <summary>
/// Every hour, queues an indexing job for each active document that has a file and no <c>sprk_searchindexcompletedon</c> and is older
/// than the grace period, through the same app-only seam the uploads use.
/// </summary>
/// <remarks>
/// <para><b>Selection</b> (one Dataverse query, paged): <c>statecode</c> active, drive id and item id both set (the pointers the
/// indexer reads; <c>sprk_hasfile</c> is a hint that can be stale), <c>sprk_searchindexcompletedon</c> empty, created at or before
/// now minus the grace period, and either never queued by this job or queued before now minus <c>RetryAfterHours</c>. Oldest first.
/// Documents <see cref="MigrationGuard"/> suppresses (an unreleased import batch, or content not migrated) are left out by the query
/// (<see cref="MigrationGuard.LeaveOutSuppressed"/>), where this environment has the columns; the guard is still asked for each row.</para>
/// <para><b>Per document.</b> One request through <see cref="IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync"/>, which
/// applies the producers' own skip rules (a type with no text, empty, too large, indexing off) and builds the job. The idempotency key
/// is the item's key with a fixed <c>catchup</c> discriminator, so a second run over the same state sends the same key (the handler's
/// marker and processing lock make the repeat a no-op) and an earlier index or retry of the item does not turn the catch-up into a
/// no-op. After a queued job the document's <c>sprk_searchindexqueuedon</c> is set (its lifecycle meaning: enqueued, not completed),
/// which is what keeps a document that can never be indexed from using a slot of every run. A failed stamp is counted and logged: the
/// document is queued again next run with the same key.</para>
/// <para><b>Bounds</b> (ADR-016). The reads are paged; the number of jobs queued per run is capped (<c>MaxDocumentsPerRun</c>), and
/// documents the seam skips for a reason of their own do not count against the cap, so a few permanently unindexable files do not use
/// up the run. They are not stamped (nothing was queued), so they match every run; a run reads at most
/// <see cref="MaxRowsScannedPerRun"/> rows, oldest first, and reports <c>scanLimitReached</c> when it stops there. If that ever shows,
/// permanently skipped documents are crowding out newer ones and the selection needs a mime filter or a marker. The rows of an import
/// the query leaves out use none of that limit and are not counted, except the ones held back by the flag alone (content not migrated,
/// no import batch): one bounded count query per run reports them as <c>flagWithoutBatch</c> (null when they could not be counted, which
/// never fails the run). A row the guard suppresses although the query read it (its batch
/// is released or rolled back and names no person for it) is counted under the guard's reason and does use the limit.</para>
/// <para><b>ADR-036 A1.</b> Registered through <c>AddScheduledJob</c> (rule 6), disabled by default; one dispatch per tick under the
/// host's lease (rule 1); one heartbeat per attempt (rule 5). Rule 3, idempotency: the key above, and a document that gets its stamp
/// stops matching. Rule 4, retry: it THROWS when Dataverse cannot be read, or when the queue refuses the first job of a run (no
/// progress is possible); a later refusal ends the run, is counted, and the next tick revisits the document (it was not stamped).</para>
/// </remarks>
public sealed class UnindexedDocumentCatchUpJob : IScheduledJob
{
    public const string JobIdConstant = "unindexed-document-catch-up";

    /// <summary>Every hour, at 20 past.</summary>
    internal const string DefaultCronSchedule = "20 * * * *";

    /// <summary>The <c>Source</c> the queued jobs are requested with (logs and telemetry).</summary>
    internal const string Source = "UnindexedDocumentCatchUp";

    /// <summary>The discriminator of the catch-up's idempotency key: <c>rag-index-{drive}-{item}-version-catchup</c>.</summary>
    internal const string KeyDiscriminator = "catchup";

    /// <summary>The per-attempt heartbeat.</summary>
    public static readonly EventId Heartbeat = new(9657, "UnindexedDocumentCatchUpHeartbeat");

    /// <summary>Rows per Dataverse page.</summary>
    internal const int PageSize = 200;

    /// <summary>The most rows one run reads, queued or not; the oldest are read first, so the rest wait for a later run.</summary>
    internal const int MaxRowsScannedPerRun = 5000;

    private const int MaxDocumentsCeiling = 1000;

    internal const string DocumentTable = "sprk_document";
    internal const string CompletedOnColumn = "sprk_searchindexcompletedon";
    internal const string QueuedOnColumn = "sprk_searchindexqueuedon";
    private const string DriveIdColumn = "sprk_graphdriveid";
    private const string ItemIdColumn = "sprk_graphitemid";
    private const string FileNameColumn = "sprk_filename";
    private const string FileSizeColumn = "sprk_filesize";
    private const string MimeTypeColumn = "sprk_mimetype";

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly IOptionsMonitor<UnindexedDocumentCatchUpOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<UnindexedDocumentCatchUpJob> _logger;

    public UnindexedDocumentCatchUpJob(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        IOptionsMonitor<UnindexedDocumentCatchUpOptions> options,
        TimeProvider timeProvider,
        ILogger<UnindexedDocumentCatchUpJob> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobId => JobIdConstant;

    public string DisplayName => "Unindexed Document Catch-up";

    public string Description =>
        "Queues an indexing job for each document that has a file and no search-index completion stamp after the grace period (GitHub #3657).";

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

            // AI search is registered only when AI is on; without it the indexing handler is absent too, so nothing is queued.
            if (services.GetService<IKnowledgeDeploymentService>() is null)
            {
                return Skip(context, started, counts, "ai-search-unavailable");
            }

            // Indexing switched off: the seam would skip every document, and nothing here would change that.
            if (services.GetService<IOptions<PostUploadIndexingOptions>>()?.Value.PostUploadEnqueueEnabled == false)
            {
                return Skip(context, started, counts, "indexing-disabled");
            }

            var work = new Work(
                services.GetRequiredService<IGenericEntityService>(),
                services.GetRequiredService<IPostUploadIndexingEnqueuer>(),
                services.GetRequiredService<MigrationGuard>(),
                tenantId,
                context,
                counts,
                Math.Clamp(options.MaxDocumentsPerRun, 1, MaxDocumentsCeiling));

            await CatchUpAsync(work, options, cancellationToken).ConfigureAwait(false);

            // No progress was possible: the queue refused the first job of the run. A retry within the tick may find it back.
            if (counts.QueueFaults > 0 && counts.Enqueued == 0)
            {
                throw new InvalidOperationException(
                    "The unindexed-document catch-up could not queue any indexing job; the host retries the run.");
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
            counts.QueueFaults > 0 ? "The queue refused a job; the run stopped there and the next run revisits the rest." : null,
            counts.Enqueued,
            _timeProvider.GetElapsedTime(started),
            Serialize(counts));
    }

    private async Task CatchUpAsync(Work work, UnindexedDocumentCatchUpOptions options, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var guardColumns = await work.Guard.PresentColumnsForAsync(MigrationGuard.DocumentTable, ct).ConfigureAwait(false);
        var createdOnOrBefore = now - TimeSpan.FromMinutes(Math.Clamp(options.GraceMinutes, 5, 7 * 24 * 60));
        var queuedBefore = now - TimeSpan.FromHours(Math.Clamp(options.RetryAfterHours, 1, 30 * 24));
        var query = BuildQuery(createdOnOrBefore, queuedBefore, guardColumns);
        work.Counts.FlagWithoutBatch = await work.Guard.CountFlaggedWithoutBatchAsync(
            Selection(createdOnOrBefore, queuedBefore), guardColumns, forContent: true, ct).ConfigureAwait(false);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = await work.Entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            work.Counts.Pages++;

            foreach (var row in page.Entities)
            {
                ct.ThrowIfCancellationRequested();

                if (work.Counts.Enqueued >= work.Cap)
                {
                    work.Counts.CapReached = true;
                    return;
                }

                if (work.Counts.Selected >= MaxRowsScannedPerRun)
                {
                    work.Counts.ScanLimitReached = true;
                    return;
                }

                work.Counts.Selected++;
                if (!await HandleAsync(work, row, guardColumns, now, ct).ConfigureAwait(false))
                {
                    return;
                }
            }

            if (!page.MoreRecords)
            {
                return;
            }

            // The paging cookie continues after the last row read, so documents stamped while this run goes on (they leave the
            // filter) do not shift the next page.
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    /// <summary>
    /// Active documents with a file pointer, no completion stamp, past the grace period, not queued within the retry period, and not
    /// suppressed by <see cref="MigrationGuard"/>. Oldest first, in pages. <paramref name="guardColumns"/> are the guard's columns this
    /// environment has (<see cref="MigrationGuard.PresentColumnsForAsync"/>): only those are selected and filtered on.
    /// </summary>
    internal static QueryExpression BuildQuery(DateTime createdOnOrBefore, DateTime queuedBefore, string[] guardColumns)
    {
        var query = Selection(createdOnOrBefore, queuedBefore);
        query.ColumnSet = new ColumnSet(DriveIdColumn, ItemIdColumn, FileNameColumn, FileSizeColumn, MimeTypeColumn);
        query.PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 };

        // Data onboarding task 016: the MigrationGuard facts (landing batch, content not migrated) come with the page, and the rows it
        // suppresses are left out here, so an import of any size uses none of MaxRowsScannedPerRun.
        query.ColumnSet.AddColumns(guardColumns);
        MigrationGuard.LeaveOutSuppressed(query, guardColumns, forContent: true);

        query.AddOrder("createdon", OrderType.Ascending);
        return query;
    }

    /// <summary>The documents the catch-up is for (see <see cref="BuildQuery"/>), before <see cref="MigrationGuard"/>; no columns, order or paging.</summary>
    private static QueryExpression Selection(DateTime createdOnOrBefore, DateTime queuedBefore)
    {
        var query = new QueryExpression(DocumentTable);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition(DriveIdColumn, ConditionOperator.NotNull);
        query.Criteria.AddCondition(ItemIdColumn, ConditionOperator.NotNull);
        query.Criteria.AddCondition(CompletedOnColumn, ConditionOperator.Null);
        query.Criteria.AddCondition("createdon", ConditionOperator.LessEqual, createdOnOrBefore);

        // The empty case is its own condition, so the query does not depend on how "less than" treats an empty column.
        var due = new FilterExpression(LogicalOperator.Or);
        due.AddCondition(QueuedOnColumn, ConditionOperator.Null);
        due.AddCondition(QueuedOnColumn, ConditionOperator.LessThan, queuedBefore);
        query.Criteria.AddFilter(due);
        return query;
    }

    /// <summary>Queues one document. False ends the run (the queue refused the job).</summary>
    private async Task<bool> HandleAsync(Work work, Entity row, string[] guardColumns, DateTime now, CancellationToken ct)
    {
        var counts = work.Counts;

        // Data onboarding task 016 (FR-19, design §9.3): a migrated document of an unreleased batch, or one whose content was
        // not migrated, is not queued and not stamped. The query leaves out what it can; this answer decides. Counted under its reason
        // code, like a file the enqueuer declines.
        var suppression = await work.Guard.GetContentSuppressionAsync(
            MigrationGuardRow.From(row, MigrationGuard.DocumentTable, guardColumns), ct).ConfigureAwait(false);
        if (suppression.IsSuppressed)
        {
            var code = suppression.ReasonCode!;
            counts.NotQueued++;
            counts.NotQueuedReasons[code] = counts.NotQueuedReasons.GetValueOrDefault(code) + 1;
            return true;
        }

        var request = new PostUploadIndexingRequest(
            TenantId: work.TenantId,
            DriveId: row.GetAttributeValue<string>(DriveIdColumn) ?? string.Empty,
            ItemId: row.GetAttributeValue<string>(ItemIdColumn) ?? string.Empty,
            FileName: row.GetAttributeValue<string>(FileNameColumn) ?? string.Empty,
            FileSizeBytes: SizeOf(row),
            ContentType: row.GetAttributeValue<string>(MimeTypeColumn),
            DocumentId: row.Id.ToString(),
            ParentEntity: null,
            Source: Source,
            CorrelationId: work.Context.CorrelationId,
            VersionDiscriminator: KeyDiscriminator);

        var result = await work.Enqueuer.EnqueueAppOnlyIfApplicableAsync(request, ct).ConfigureAwait(false);

        if (result.JobSubmitted)
        {
            counts.Enqueued++;
            await StampQueuedAsync(work, row.Id, now, ct).ConfigureAwait(false);
            return true;
        }

        if (result.SkipReason is { } reason)
        {
            // A reason of the file's own (no text, empty, too large): no job would index it, and it uses no slot of the cap.
            counts.NotQueued++;
            counts.NotQueuedReasons[reason] = counts.NotQueuedReasons.GetValueOrDefault(reason) + 1;
            return true;
        }

        // The queue refused the job (or the run was cancelled while queueing). The queue is most likely down for every document, so
        // the run ends here; the document was not stamped, so the next run finds it again.
        counts.QueueFaults++;
        ct.ThrowIfCancellationRequested();
        return false;
    }

    /// <summary>
    /// Sets the document's <c>sprk_searchindexqueuedon</c>. Never fails the run: without the stamp the document is queued again next
    /// run, with the same idempotency key.
    /// </summary>
    private async Task StampQueuedAsync(Work work, Guid documentId, DateTime now, CancellationToken ct)
    {
        try
        {
            await work.Entities.UpdateAsync(
                DocumentTable, documentId, new Dictionary<string, object> { [QueuedOnColumn] = now }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            work.Counts.StampFaults++;
            _logger.LogWarning(
                "Unindexed-document catch-up: document {DocumentId} was queued but could not be stamped ({ExceptionType}); the next run queues it again with the same key.",
                documentId, ex.GetType().Name);
        }
    }

    private static long? SizeOf(Entity row) =>
        row.Contains(FileSizeColumn)
            ? row[FileSizeColumn] switch
            {
                int size => size,
                long size => size,
                decimal size => (long)size,
                _ => null,
            }
            : null;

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
            "Unindexed document catch-up attempt {Attempt}: failed={Failed} skipped={Skipped} pages={Pages} selected={Selected} enqueued={Enqueued} "
            + "notQueued={NotQueued} flagWithoutBatch={FlagWithoutBatch} stampFaults={StampFaults} queueFaults={QueueFaults} capReached={CapReached} scanLimitReached={ScanLimitReached} "
            + "correlationId={CorrelationId}",
            context.Attempt, counts.Failed, counts.SkippedReason ?? "no", counts.Pages, counts.Selected, counts.Enqueued,
            counts.NotQueued, counts.FlagWithoutBatch, counts.StampFaults, counts.QueueFaults, counts.CapReached, counts.ScanLimitReached,
            context.CorrelationId);

    private static string Serialize(RunCounts counts) => JsonSerializer.Serialize(counts, ResultJsonOptions);

    /// <summary>What one run works with.</summary>
    private sealed record Work(
        IGenericEntityService Entities,
        IPostUploadIndexingEnqueuer Enqueuer,
        MigrationGuard Guard,
        string TenantId,
        JobRunContext Context,
        RunCounts Counts,
        int Cap);

    /// <summary>The run's counts (ResultJson).</summary>
    internal sealed class RunCounts
    {
        public string? SkippedReason { get; set; }
        public bool Failed { get; set; }
        public int Pages { get; set; }
        public int Selected { get; set; }
        public int Enqueued { get; set; }
        public int NotQueued { get; set; }
        public Dictionary<string, int> NotQueuedReasons { get; } = new(StringComparer.Ordinal);

        /// <summary>Documents the query left out for the content flag alone, with no import batch; null when they were not counted.</summary>
        public int? FlagWithoutBatch { get; set; }

        public int StampFaults { get; set; }
        public int QueueFaults { get; set; }
        public bool CapReached { get; set; }
        public bool ScanLimitReached { get; set; }
    }
}
