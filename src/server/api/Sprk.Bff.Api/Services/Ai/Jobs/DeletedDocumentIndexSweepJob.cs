// deleted-document-chunks (GitHub #3351; ADR-036 A1, ADR-052).
//
// Component Justification (CLAUDE.md §11):
//   (1) Existing — RecordSyncJob's removal pass removes rows of deleted records from the records index only; MatterTypeIndexSyncJob
//       keeps matter types current on the same document chunks but never removes any; IRagService.DeleteBySourceDocumentAsync removes
//       one page of one document's chunks from the knowledge index, and only when a caller already knows the document was deleted
//       (a delete made in the model-driven app reaches no caller).
//   (2) Extension — not extended: those jobs work on a different index (records) or on a different responsibility (merging a field
//       onto chunks), and this pass needs the knowledge index reached per tenant deployment plus the discovery index, keyed by
//       document, with its own read-back rules; folding it into either would give one job two unrelated schedules and failure modes.
//   (3) Cost of doing nothing — the chunks of deleted documents stay in both indexes for good, and every search that reaches one
//       looks the document up, logs a fault and returns a short page.
//
// Placement (bff-extensions.md): BFF, on the ADR-036 host (ADR-052: no Function or Container Apps Job signal — short, idempotent,
// index reads and deletes plus Dataverse reads; the work is bounded by the number of deleted documents). No endpoint, no package.

using System.Text.Json;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Models;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai;

namespace Sprk.Bff.Api.Services.Ai.Jobs;

/// <summary>Configuration of <see cref="DeletedDocumentIndexSweepJob"/> (section <c>DeletedDocumentIndexSweep</c>).</summary>
public sealed class DeletedDocumentIndexSweepOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "DeletedDocumentIndexSweep";

    /// <summary>
    /// Whether the job is enabled. Default false, as for the record sync job: the pass deletes the chunks of every document this
    /// environment's Dataverse does not hold, so it is turned on only where the search service and tenant serve this one environment.
    /// </summary>
    public bool Enabled { get; set; }
}

/// <summary>
/// Every six hours, removes from the knowledge index and the discovery index the chunks of documents that no longer exist in Dataverse
/// (deleted in the model-driven app, or through the BFF route that deletes only the row).
/// </summary>
/// <remarks>
/// <para><b>Per index.</b> The distinct document ids of this tenant's chunks are listed in document-id order (each page asks for the ids
/// after the last one read, so no offset limit applies), then every <c>sprk_document</c> id Dataverse holds (inactive documents
/// included). Each indexed id that is a GUID and is missing from Dataverse's list is read back on its own, and only a "not found" answer
/// makes it deleted. The index is listed first, so a document created during the run is never taken for deleted. Only after every
/// candidate of the index is confirmed are that index's chunks of those documents deleted (every key collected first, then deleted).</para>
/// <para><b>Nothing is removed</b> from an index when Dataverse cannot be read (the run fails and is retried), when Dataverse returns no
/// documents while the index lists some, when a document missing from the list still exists (the list was incomplete), or when a
/// read-back is refused. Chunks whose document id is not a GUID, and other tenants' chunks, are never touched.</para>
/// <para><b>ADR-036 A1.</b> Registered through <c>AddScheduledJob</c> (rule 6); one dispatch per tick under the host's lease (rule 1);
/// one heartbeat per attempt (rule 5). Rule 3, idempotency: deleting a chunk that is already gone succeeds, so a re-run, a retried
/// attempt or a manual "Run Now" converges on the same state, and a run over an index with no stale chunks writes nothing. Rule 4,
/// retry: it THROWS when Dataverse cannot be read, the knowledge-index pass faulted or every index pass faulted, and otherwise counts the
/// faulted passes and completes, because the next run repeats them.</para>
/// </remarks>
public sealed class DeletedDocumentIndexSweepJob : IScheduledJob
{
    public const string JobIdConstant = "deleted-document-index-sweep";

    /// <summary>Every six hours, off the hour.</summary>
    internal const string DefaultCronSchedule = "40 */6 * * *";

    /// <summary>The per-attempt heartbeat.</summary>
    public static readonly EventId Heartbeat = new(9351, "DeletedDocumentIndexSweepHeartbeat");

    private const string DocumentTable = "sprk_document";
    private const string DocumentIdColumn = "sprk_documentid";
    private const int IndexPageSize = 1000;
    private const int DataversePageSize = 5000;

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly IOptionsMonitor<DeletedDocumentIndexSweepOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DeletedDocumentIndexSweepJob> _logger;

    public DeletedDocumentIndexSweepJob(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        IOptionsMonitor<DeletedDocumentIndexSweepOptions> options,
        TimeProvider timeProvider,
        ILogger<DeletedDocumentIndexSweepJob> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobId => JobIdConstant;

    public string DisplayName => "Deleted Document Index Sweep";

    public string Description =>
        "Removes from the knowledge and discovery search indexes the chunks of documents that no longer exist in Dataverse (GitHub #3351).";

    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _timeProvider.GetTimestamp();
        var counts = new SweepCounts();

        if (!_options.CurrentValue.Enabled)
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

            // AI search is registered only when AI is on; without it there is no index to sweep.
            var deployments = services.GetService<IKnowledgeDeploymentService>();
            if (deployments is null)
            {
                counts.SkippedReason = "ai-search-unavailable";
                LogHeartbeat(context, counts);
                return Skipped(started, counts);
            }

            var entities = services.GetRequiredService<IGenericEntityService>();
            var passes = new List<IndexPass>
            {
                new(
                    services.GetService<IOptions<AiSearchOptions>>()?.Value.KnowledgeIndexName ?? new AiSearchOptions().KnowledgeIndexName,
                    await deployments.GetSearchClientAsync(tenantId, cancellationToken).ConfigureAwait(false)),
            };

            var discoveryName = services.GetService<IOptions<AiSearchOptions>>()?.Value.DiscoveryIndexName;
            var indexClient = services.GetService<SearchIndexClient>();
            if (!string.IsNullOrWhiteSpace(discoveryName) && indexClient is not null)
            {
                passes.Add(new IndexPass(discoveryName, indexClient.GetSearchClient(discoveryName)));
            }

            await SweepAsync(passes, entities, tenantId, counts, cancellationToken).ConfigureAwait(false);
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
            counts.IndexFaults > 0 ? $"{counts.IndexFaults} of {counts.IndexesAttempted} index passes failed and are repeated by the next run." : null,
            counts.DocumentsRemoved,
            _timeProvider.GetElapsedTime(started),
            Serialize(counts));
    }

    private async Task SweepAsync(List<IndexPass> passes, IGenericEntityService entities, string tenantId, SweepCounts counts, CancellationToken ct)
    {
        counts.IndexesAttempted = passes.Count;

        // The indexes first, then Dataverse: an id listed here belongs to a document that existed before the Dataverse read below, so a
        // document created during the run is never taken for deleted.
        foreach (var pass in passes)
        {
            try
            {
                pass.DocumentIds = await ListDocumentIdsAsync(pass.Client, tenantId, ct).ConfigureAwait(false);
                counts.DocumentsListed += pass.DocumentIds.Count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Fault(pass, counts, ex);
            }
        }

        // Dataverse is read only when an index lists something. A failed read propagates: nothing can be decided, so the run fails.
        HashSet<Guid>? liveIds = null;
        if (passes.Any(p => p.DocumentIds is { Count: > 0 }))
        {
            liveIds = await ReadLiveDocumentIdsAsync(entities, ct).ConfigureAwait(false);
        }

        foreach (var pass in passes.Where(p => !p.Faulted && p.DocumentIds is { Count: > 0 }))
        {
            try
            {
                await SweepIndexAsync(pass, liveIds!, entities, tenantId, counts, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Fault(pass, counts, ex);
            }
        }

        // The knowledge index is the one search reads; a run that could not sweep it made no progress that matters, so the host retries.
        if (passes.Count > 0 && (counts.IndexFaults == counts.IndexesAttempted || passes[0].Faulted))
        {
            throw new InvalidOperationException(
                $"The deleted-document sweep could not sweep the knowledge index ({counts.IndexFaults} of {counts.IndexesAttempted} index passes failed); the host retries the run.");
        }
    }

    private void Fault(IndexPass pass, SweepCounts counts, Exception ex)
    {
        pass.Faulted = true;
        counts.IndexFaults++;
        _logger.LogError(ex, "Deleted-document sweep: the pass over index {IndexName} failed; nothing more is removed from it this run.", pass.IndexName);
    }

    private async Task SweepIndexAsync(IndexPass pass, HashSet<Guid> liveIds, IGenericEntityService entities, string tenantId, SweepCounts counts, CancellationToken ct)
    {
        var listed = pass.DocumentIds!;
        if (liveIds.Count == 0)
        {
            counts.EmptyDataverseGuards++;
            _logger.LogWarning(
                "Deleted-document sweep: Dataverse returned no documents while index {IndexName} lists {Count}; nothing is removed.",
                pass.IndexName, listed.Count);
            return;
        }

        var candidates = new List<(string IndexId, Guid DocumentId)>();
        foreach (var indexId in listed)
        {
            if (!Guid.TryParse(indexId, out var documentId))
            {
                counts.NonGuidSkipped++;
            }
            else if (!liveIds.Contains(documentId))
            {
                candidates.Add((indexId, documentId));
            }
        }

        // A listing can be incomplete without failing (the identity lost read access to part of the table). Every candidate is read
        // back on its own before anything is deleted: only "not found" counts as deleted. One candidate that is still there means the
        // listing missed documents, and a refused read throws, so in both cases nothing is removed from this index.
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (!await IsConfirmedDeletedAsync(entities, candidate.DocumentId, ct).ConfigureAwait(false))
            {
                // Thrown, not returned: the pass counts as failed, so it shows in the run result and the heartbeat.
                throw new InvalidOperationException(
                    $"A {DocumentTable} missing from the Dataverse listing still exists, so the listing is incomplete; nothing is removed from index {pass.IndexName}.");
            }
        }

        counts.DocumentsConfirmedDeleted += candidates.Count;
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            await DeleteDocumentChunksAsync(pass, tenantId, candidate.IndexId, counts, ct).ConfigureAwait(false);
        }

        if (candidates.Count > 0)
        {
            _logger.LogInformation(
                "Deleted-document sweep: index {IndexName} listed {Listed} documents; {Candidates} are deleted in Dataverse.",
                pass.IndexName, listed.Count, candidates.Count);
        }
    }

    // ── index reads and deletes ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The distinct document ids of this tenant's chunks, read in document-id order: each page asks for the ids after the last one read,
    /// so no offset limit applies and chunks added or removed meanwhile do not shift the pages.
    /// </summary>
    private async Task<List<string>> ListDocumentIdsAsync(SearchClient index, string tenantId, CancellationToken ct)
    {
        var baseFilter = $"tenantId eq '{Escape(tenantId)}' and documentId ne null";
        var ids = new List<string>();
        string? last = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            // "gt", not "ge": the other chunks of the last document are not needed (its id is already known), and the next page can
            // never start on the same id, so the listing always moves forward.
            var options = new SearchOptions
            {
                Filter = last is null ? baseFilter : $"{baseFilter} and documentId gt '{Escape(last)}'",
                Size = IndexPageSize,
            };
            options.Select.Add("documentId");
            options.OrderBy.Add("documentId asc");

            var response = await index.SearchAsync<KnowledgeDocument>("*", options, ct).ConfigureAwait(false);
            var rows = 0;
            string? pageLast = null;
            await foreach (var result in response.Value.GetResultsAsync().WithCancellation(ct).ConfigureAwait(false))
            {
                rows++;
                var documentId = result.Document.DocumentId;
                if (documentId is null)
                {
                    continue;
                }

                if (!string.Equals(documentId, pageLast, StringComparison.Ordinal))
                {
                    ids.Add(documentId);
                    pageLast = documentId;
                }
            }

            if (rows < IndexPageSize || pageLast is null || string.Equals(pageLast, last, StringComparison.Ordinal))
            {
                return ids;
            }

            last = pageLast;
        }
    }

    /// <summary>
    /// Deletes this index's chunks of one document. Every key is collected first and deleted afterwards: the index applies deletes
    /// with a delay, so searching again after a delete could return the same keys (the approach of <c>RagService</c>'s file-chunk
    /// trim). A rejected delete leaves the chunk, and the next run finds it again. The listing pages by skip, which the service caps
    /// at 100,000, far above the chunk count of one document.
    /// </summary>
    private async Task DeleteDocumentChunksAsync(IndexPass pass, string tenantId, string documentId, SweepCounts counts, CancellationToken ct)
    {
        var filter = $"tenantId eq '{Escape(tenantId)}' and documentId eq '{Escape(documentId)}'";
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (var skip = 0; ; skip += IndexPageSize)
        {
            ct.ThrowIfCancellationRequested();

            var options = new SearchOptions { Filter = filter, Size = IndexPageSize, Skip = skip };
            options.Select.Add("id");
            var response = await pass.Client.SearchAsync<KnowledgeDocument>("*", options, ct).ConfigureAwait(false);
            var returned = 0;
            var added = 0;
            await foreach (var result in response.Value.GetResultsAsync().WithCancellation(ct).ConfigureAwait(false))
            {
                returned++;
                if (!string.IsNullOrEmpty(result.Document.Id) && seen.Add(result.Document.Id))
                {
                    keys.Add(result.Document.Id);
                    added++;
                }
            }

            if (returned < IndexPageSize || added == 0)
            {
                break;
            }
        }

        var removed = 0;
        for (var offset = 0; offset < keys.Count; offset += IndexPageSize)
        {
            ct.ThrowIfCancellationRequested();
            var batch = IndexDocumentsBatch.Delete("id", keys.Skip(offset).Take(IndexPageSize));
            var outcome = await pass.Client.IndexDocumentsAsync(batch, new IndexDocumentsOptions { ThrowOnAnyError = false }, ct).ConfigureAwait(false);
            removed += outcome.Value.Results.Count(r => r.Succeeded);
        }

        counts.ChunksRemoved += removed;
        if (removed == keys.Count)
        {
            counts.DocumentsRemoved++;
            return;
        }

        counts.DocumentsPartial++;
        _logger.LogWarning(
            "Deleted-document sweep: index {IndexName} kept {Kept} of {Total} chunks of a deleted document (deletes refused); the next run repeats.",
            pass.IndexName, keys.Count - removed, keys.Count);
    }

    private static string Escape(string value) => value.Replace("'", "''");

    // ── Dataverse reads ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Every <c>sprk_document</c> id Dataverse holds, in any state. Throws when Dataverse cannot be read, so a failed read never looks like an empty table.</summary>
    private static async Task<HashSet<Guid>> ReadLiveDocumentIdsAsync(IGenericEntityService entities, CancellationToken ct)
    {
        var query = new QueryExpression(DocumentTable)
        {
            ColumnSet = new ColumnSet(DocumentIdColumn),
            PageInfo = new PagingInfo { Count = DataversePageSize, PageNumber = 1 },
        };

        var ids = new HashSet<Guid>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in page.Entities)
            {
                ids.Add(row.Id);
            }

            if (!page.MoreRecords)
            {
                return ids;
            }

            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    /// <summary>
    /// Reads one document by id: false when the read returns, true when Dataverse answers "not found". Any other answer (a refused
    /// read, an outage) throws, so the pass removes nothing.
    /// </summary>
    /// <remarks>
    /// Only the typed not-found fault (<c>0x80040217</c>), as <see cref="Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.IsRecordNotFoundInChain"/>
    /// reads it, confirms a deletion here. <see cref="DataverseServiceClientImpl.IsRecordNotFound"/>
    /// also accepts message text, which is right for a read that only drops a search result, but this answer deletes chunks, so a
    /// message that merely says "does not exist" is treated like any other failure.
    /// </remarks>
    private static async Task<bool> IsConfirmedDeletedAsync(IGenericEntityService entities, Guid documentId, CancellationToken ct)
    {
        try
        {
            await entities.RetrieveAsync(DocumentTable, documentId, [DocumentIdColumn], ct).ConfigureAwait(false);
            return false;
        }
        catch (Exception ex) when (Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return true;
        }
    }

    // ── result ───────────────────────────────────────────────────────────────────────────────────────────────────

    private JobRunResult Skipped(long started, SweepCounts counts) =>
        new(true, null, 0, _timeProvider.GetElapsedTime(started), Serialize(counts), Skipped: true);

    private void LogHeartbeat(JobRunContext context, SweepCounts counts) =>
        _logger.LogInformation(
            Heartbeat,
            "Deleted document index sweep attempt {Attempt}: failed={Failed} skipped={Skipped} indexes={Indexes} indexFaults={IndexFaults} "
            + "documentsListed={Listed} nonGuid={NonGuid} confirmedDeleted={Confirmed} documentsRemoved={Removed} chunksRemoved={Chunks} "
            + "partial={Partial} emptyDataverse={EmptyDataverse} correlationId={CorrelationId}",
            context.Attempt, counts.Failed, counts.SkippedReason ?? "no", counts.IndexesAttempted, counts.IndexFaults,
            counts.DocumentsListed, counts.NonGuidSkipped, counts.DocumentsConfirmedDeleted, counts.DocumentsRemoved, counts.ChunksRemoved,
            counts.DocumentsPartial, counts.EmptyDataverseGuards, context.CorrelationId);

    private static string Serialize(SweepCounts counts) => JsonSerializer.Serialize(counts, ResultJsonOptions);

    private sealed class IndexPass(string indexName, SearchClient client)
    {
        public string IndexName { get; } = indexName;
        public SearchClient Client { get; } = client;
        public List<string>? DocumentIds { get; set; }
        public bool Faulted { get; set; }
    }

    /// <summary>The run's counts (ResultJson).</summary>
    internal sealed class SweepCounts
    {
        public string? SkippedReason { get; set; }
        public bool Failed { get; set; }
        public int IndexesAttempted { get; set; }
        public int IndexFaults { get; set; }
        public int DocumentsListed { get; set; }
        public int NonGuidSkipped { get; set; }
        public int DocumentsConfirmedDeleted { get; set; }
        public int DocumentsRemoved { get; set; }
        public int ChunksRemoved { get; set; }
        public int DocumentsPartial { get; set; }
        public int EmptyDataverseGuards { get; set; }
    }
}
