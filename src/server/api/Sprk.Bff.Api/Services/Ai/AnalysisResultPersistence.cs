using System.Text.Json;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Resilience;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai.ReviewMemo;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Handles output storage, RAG indexing enqueue and working document finalization for the analysis
/// pipeline. Extracted from AnalysisOrchestrationService to reduce constructor dependency count (ADR-010).
/// </summary>
/// <remarks>
/// unified-access-control-r2 task 162 (owner round 10 item 1): the export execution, export telemetry and
/// save-to-SPE members were DELETED with their only callers, POST /api/ai/analysis/{analysisId}/export and
/// /save (no caller in the repo, not in any published API description).
/// </remarks>
public class AnalysisResultPersistence
{
    private readonly IAnalysisDataverseService _analysisService;
    private readonly IDocumentDataverseService _documentService;
    private readonly IWorkingDocumentService _workingDocumentService;
    private readonly IStorageRetryPolicy _storageRetryPolicy;
    private readonly JobSubmissionService? _jobSubmissionService;
    private readonly IPostUploadIndexingEnqueuer? _postUploadIndexingEnqueuer;
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownership;
    private readonly ILogger<AnalysisResultPersistence> _logger;

    public AnalysisResultPersistence(
        IAnalysisDataverseService analysisService,
        IDocumentDataverseService documentService,
        IWorkingDocumentService workingDocumentService,
        IStorageRetryPolicy storageRetryPolicy,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        ILogger<AnalysisResultPersistence> logger,
        JobSubmissionService? jobSubmissionService = null,
        IPostUploadIndexingEnqueuer? postUploadIndexingEnqueuer = null)
    {
        _analysisService = analysisService;
        _documentService = documentService;
        _workingDocumentService = workingDocumentService;
        _storageRetryPolicy = storageRetryPolicy;
        // Task 146: the analysis rows this class creates (and their outputs) are owned by the analysed document's team
        // — the named Secure team for a document of a secure record. Required, like the resolver's registration.
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _logger = logger;
        _jobSubmissionService = jobSubmissionService;
        _postUploadIndexingEnqueuer = postUploadIndexingEnqueuer;
    }

    /// <summary>
    /// Update the working document content in Dataverse.
    /// </summary>
    public Task UpdateWorkingDocumentAsync(Guid analysisId, string content, CancellationToken cancellationToken)
    {
        return _workingDocumentService.UpdateWorkingDocumentAsync(analysisId, content, cancellationToken);
    }

    /// <summary>
    /// Finalize the analysis record in Dataverse: <c>sprk_analysisstatus</c> = Completed and <c>sprk_completedon</c>
    /// (<see cref="IWorkingDocumentService.FinalizeAnalysisAsync"/>); <c>statuscode</c>/<c>statecode</c> are not written. Returns
    /// <c>false</c> when the write failed (logged by the service; informational: <see cref="SaveResultAsync"/> does not change its result).
    /// </summary>
    public Task<bool> FinalizeAnalysisAsync(Guid analysisId, int inputTokens, int outputTokens, CancellationToken cancellationToken)
    {
        return _workingDocumentService.FinalizeAnalysisAsync(analysisId, inputTokens, outputTokens, cancellationToken);
    }

    /// <summary>
    /// spaarkeai-mcp-bff-api-r2 task 037a (D-037-engine): THE save of a node run's result to its analysis, moved unchanged out of the
    /// Analysis wrapper's node branch so the wrapper and the engine (a run that carries an <c>AnalysisId</c>) save the same way.
    /// <list type="bullet">
    /// <item>A failed run (<see cref="NodeRunResultCollector.RunFailed"/>): its streamed text, if any, becomes the working document; the
    /// analysis is not finalized.</item>
    /// <item>A finished run: the Deliver Output node's text, else the streamed text, else every successful AI node's output
    /// (<see cref="NodeRunResultCollector"/>: a non-streaming AI node streams nothing), becomes the working document, then the analysis
    /// is finalized (status Completed). When there is no text at all, nothing is written, the status is NOT set to Completed (issue
    /// #3757: an empty run must not read as Completed) and only <c>sprk_completedon</c> is written; the outcome's status stays
    /// <see cref="NodeRunSaveOutcome.FailedStatus"/>. Both cases are <see cref="SaveResultAsync"/>.</item>
    /// </list>
    /// Task 037 review F-A: the working document is written through <see cref="IWorkingDocumentService.TryUpdateWorkingDocumentAsync"/>,
    /// which reports a failure, clipped to <see cref="WorkingDocumentMaxChars"/> with <see cref="WorkingDocumentTruncatedMarker"/>
    /// (<see cref="ClipToWorkingDocumentLimit"/>). When that write fails the analysis is NOT finalized (it would read as Completed with an
    /// empty working document), and <see cref="NodeRunSaveOutcome.ContentSaved"/> is <c>false</c>. The finalize is the
    /// <see cref="FinalizeAnalysisAsync"/> write; a failed finalize is logged by the service and does not change the outcome (the content
    /// is saved). Other faults propagate, as they did in the wrapper.
    /// </summary>
    /// <param name="analysisId">The <c>sprk_analysis</c> to save to: the analysis its caller created or was handed, never a caller-chosen one.</param>
    /// <param name="run">The run's events, observed to the end (or to its failure).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<NodeRunSaveOutcome> SaveNodeRunAsync(Guid analysisId, NodeRunResultCollector run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        var (deliverOutput, streamed, aiOutput, hasFailedNodes, runFailed, tokensIn, tokensOut) = run.Snapshot();

        if (runFailed)
        {
            // On run-level failure, persist what we have.
            var failedRunSaved = string.IsNullOrEmpty(streamed)
                || await WriteWorkingDocumentAsync(analysisId, streamed, cancellationToken);

            return new NodeRunSaveOutcome(streamed, NodeRunSaveOutcome.FailedStatus, null, null, tokensIn, tokensOut, failedRunSaved);
        }

        // Prefer the Deliver Output node's rendered result; then the content streamed by every node; then the last AI node's output
        // (a non-streaming AI node streams nothing and has no Deliver Output node after it - issue #3757).
        var finalContent = !string.IsNullOrEmpty(deliverOutput) ? deliverOutput
            : !string.IsNullOrEmpty(streamed) ? streamed
            : aiOutput ?? string.Empty;

        var status = NodeRunSaveOutcome.CompletedStatus;
        bool? partialStorage = null;
        string? storageMessage = null;
        if (hasFailedNodes && !string.IsNullOrEmpty(finalContent))
        {
            status = NodeRunSaveOutcome.CompletedWithWarningsStatus;
            partialStorage = true;
            storageMessage = NodeRunSaveOutcome.PartialResultsMessage;
        }
        else if (string.IsNullOrEmpty(finalContent))
        {
            status = NodeRunSaveOutcome.FailedStatus;
        }

        // The one write-then-finalize rule (SaveResultAsync), shared with the Console's tool branch.
        var contentSaved = await SaveResultAsync(analysisId, finalContent, tokensIn, tokensOut, cancellationToken);
        return new NodeRunSaveOutcome(finalContent, status, partialStorage, storageMessage, tokensIn, tokensOut, contentSaved);
    }


    /// <summary>
    /// THE write-then-finalize rule for a finished run's result (issue #3757; one owner, used by the node path
    /// (<see cref="SaveNodeRunAsync"/>) and the Console's tool branch (<c>AnalysisOrchestrationService</c>)).
    /// <list type="bullet">
    /// <item>Content: clipped to <see cref="WorkingDocumentMaxChars"/> (<see cref="ClipToWorkingDocumentLimit"/>), written with
    /// <see cref="IWorkingDocumentService.TryUpdateWorkingDocumentAsync"/>; only when that write returned <c>true</c> is the analysis
    /// finalized (status Completed, completion time). A failed write leaves the analysis as created (it would otherwise read as
    /// Completed with an empty document) and returns <c>false</c>.</item>
    /// <item>No content (the run finished and produced nothing, for example side-effect nodes only): nothing is written to the
    /// working document and the status is NOT set to Completed; only <c>sprk_completedon</c> is written
    /// (<see cref="IWorkingDocumentService.CompleteWithoutOutputAsync"/>), so the results reader can tell "nothing produced" from "save
    /// failed".</item>
    /// </list>
    /// A failed finalize or completion-time write is logged by <see cref="WorkingDocumentService"/> and does not change the result: the
    /// content is saved, so this still returns <c>true</c>.
    /// </summary>
    /// <returns><c>false</c> only when there was content and its write failed.</returns>
    public async Task<bool> SaveResultAsync(Guid analysisId, string? content, int inputTokens, int outputTokens, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(content))
        {
            await _workingDocumentService.CompleteWithoutOutputAsync(analysisId, cancellationToken);
            return true;
        }

        if (!await WriteWorkingDocumentAsync(analysisId, content, cancellationToken))
        {
            return false;
        }

        await FinalizeAnalysisAsync(analysisId, inputTokens, outputTokens, cancellationToken);
        return true;
    }
    /// <summary>The length limit of <c>sprk_analysis.sprk_workingdocument</c> (docs/data-model/json-field-schemas.md).</summary>
    internal const int WorkingDocumentMaxChars = 100_000;

    /// <summary>What a clipped working document ends with, so a reader sees that the output was cut.</summary>
    internal const string WorkingDocumentTruncatedMarker = "\n\n[truncated — the full output exceeded the analysis size limit]";

    /// <summary>
    /// <paramref name="content"/> as it fits <see cref="WorkingDocumentMaxChars"/>: unchanged when it fits, else its start followed by
    /// <see cref="WorkingDocumentTruncatedMarker"/>, never ending between the two halves of a surrogate pair (pure).
    /// </summary>
    internal static string ClipToWorkingDocumentLimit(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length <= WorkingDocumentMaxChars)
        {
            return content;
        }

        var keep = WorkingDocumentMaxChars - WorkingDocumentTruncatedMarker.Length;
        if (char.IsHighSurrogate(content[keep - 1]))
        {
            keep--;
        }

        return string.Concat(content.AsSpan(0, keep), WorkingDocumentTruncatedMarker);
    }

    private Task<bool> WriteWorkingDocumentAsync(Guid analysisId, string content, CancellationToken cancellationToken) =>
        _workingDocumentService.TryUpdateWorkingDocumentAsync(analysisId, ClipToWorkingDocumentLimit(content), cancellationToken);

    /// <summary>
    /// Store Document Profile outputs in Dataverse with dual storage and soft failure handling.
    /// Stores outputs in both sprk_analysisoutput (always) and sprk_document fields (with retry).
    /// </summary>
    /// <param name="requestedBy">Task 146 c1-r1 (owner round 13 item 9): the person who ran the profile, recorded on the
    /// app-only analysis and output rows as their creator person; <c>null</c> when nobody did (a background profile).</param>
    public async Task<DocumentProfileResult> StoreDocumentProfileOutputsAsync(
        Guid analysisId,
        Guid documentId,
        string playbookName,
        Dictionary<string, string?> toolResults,
        CancellationToken cancellationToken,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null)
    {
        try
        {
            // Step 1: Use existing analysis record if analysisId was provided, otherwise create a new one.
            //
            // Task 146: the analysis and its outputs are owned by a TEAM — a new analysis by its document's team, the
            // outputs of an existing analysis by that analysis's team (record-first) — the named Secure team for a
            // secure record. A REFUSAL skips the analysis rows only (logged; best-effort, never a failed profile): the
            // document-field mapping below still runs, since it writes no new row. A Dataverse FAULT is not a refusal
            // and falls to the outer catch.
            Guid dataverseAnalysisId;
            var owner = await _ownership.ResolveOwnerAsync(
                (analysisId != Guid.Empty
                    ? new Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext
                    {
                        TargetEntityLogicalName = "sprk_analysis",
                        TargetRecordId = analysisId,
                    }
                    : AppOnlyAnalysisService.OwnershipOfNewAnalysis(documentId))
                    with
                { RequestedBy = requestedBy },
                cancellationToken);

            if (!owner.IsOwned)
            {
                _logger.LogWarning(
                    "[OWNERSHIP-REFUSED] Document Profile analysis rows NOT written for document {DocumentId}: {Reason} "
                    + "({Code}). The document fields are still mapped (task 146).",
                    documentId, owner.Reason, owner.RefusalCode);
                dataverseAnalysisId = analysisId;
            }
            else if (analysisId != Guid.Empty)
            {
                _logger.LogInformation(
                    "Using existing analysis record for Document Profile: AnalysisId={AnalysisId}, DocumentId={DocumentId}",
                    analysisId, documentId);
                dataverseAnalysisId = analysisId;
            }
            else
            {
                _logger.LogInformation(
                    "Creating new analysis record for Document Profile: DocumentId={DocumentId}",
                    documentId);
                dataverseAnalysisId = await _analysisService.CreateAnalysisAsync(
                    documentId,
                    $"Document Profile - {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}",
                    playbookId: null,
                    owningTeamId: owner.OwningTeamId,
                    createdByPersonId: owner.CreatedByPerson, // task 146 c1-r1
                    ct: cancellationToken);
            }

            // Step 2: Store outputs in sprk_analysisoutput (critical path) — owned like their analysis.
            if (owner.IsOwned)
            {
                _logger.LogInformation(
                    "Storing {OutputCount} outputs in sprk_analysisoutput for analysis {AnalysisId}",
                    toolResults.Count, dataverseAnalysisId);

                var sortOrder = 0;
                foreach (var (outputTypeName, value) in toolResults)
                {
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        _logger.LogDebug("Skipping empty output for type {OutputType}", outputTypeName);
                        continue;
                    }

                    var output = new AnalysisOutputEntity
                    {
                        Name = outputTypeName,
                        Value = value,
                        AnalysisId = dataverseAnalysisId,
                        OutputTypeId = null,
                        SortOrder = sortOrder++,
                        OwningTeamId = owner.OwningTeamId,
                        CreatedByPersonId = owner.CreatedByPerson, // task 146 c1-r1
                    };

                    await _analysisService.CreateAnalysisOutputAsync(output, cancellationToken);
                    _logger.LogDebug("Stored output {OutputType} in sprk_analysisoutput", outputTypeName);
                }
            }

            // A full success that skipped the analysis rows on an ownership refusal is reported as partial (task 146).
            DocumentProfileResult Done() => owner.IsOwned
                ? DocumentProfileResult.FullSuccess(dataverseAnalysisId)
                : DocumentProfileResult.PartialSuccess(
                    dataverseAnalysisId,
                    "Document Profile completed, but its analysis record was not saved: " + owner.Reason + ".");

            // Step 3: Map outputs to sprk_document fields (optional path, with retry)
            if (playbookName.Equals("Document Profile", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    _logger.LogInformation(
                        "Mapping Document Profile outputs to sprk_document fields for document {DocumentId}",
                        documentId);

                    var fieldMapping = DocumentProfileFieldMapper.CreateFieldMapping(toolResults);

                    if (fieldMapping.Count == 0)
                    {
                        _logger.LogWarning(
                            "No mappable outputs found for Document Profile. Skipping document field update.");
                        return Done();
                    }

                    await _storageRetryPolicy.ExecuteAsync(async ct =>
                    {
                        await _documentService.UpdateDocumentFieldsAsync(
                            documentId.ToString(),
                            fieldMapping,
                            ct);

                        _logger.LogInformation(
                            "Successfully mapped {FieldCount} outputs to sprk_document fields",
                            fieldMapping.Count);

                    }, cancellationToken);

                    return Done();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "[STORAGE-SOFT-FAIL] Failed to map outputs to sprk_document fields after retries. " +
                        "Outputs preserved in sprk_analysisoutput for analysis {AnalysisId}",
                        dataverseAnalysisId);

                    return DocumentProfileResult.PartialSuccess(
                        dataverseAnalysisId,
                        "Document Profile completed. Some fields could not be updated. View full results in the Analysis tab.");
                }
            }

            return Done();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to store Document Profile outputs for analysis {AnalysisId}",
                analysisId);

            return DocumentProfileResult.Failure(
                $"Failed to store analysis outputs: {ex.Message}",
                analysisId);
        }
    }

    /// <summary>
    /// Enqueues a RAG indexing job to the Service Bus queue so the document
    /// is indexed into Azure AI Search in the background after analysis completes.
    /// Implements ADR-004 (idempotent job contract; an IJobHandler dispatched by ServiceBusJobProcessor).
    /// </summary>
    public async Task EnqueueRagIndexingJobAsync(
        string analysisId,
        string documentId,
        string tenantId,
        string? driveId,
        string? itemId,
        CancellationToken cancellationToken)
    {
        if (_postUploadIndexingEnqueuer is null)
        {
            _logger.LogDebug(
                "IPostUploadIndexingEnqueuer not available -- skipping RAG indexing job enqueue for analysis {AnalysisId}",
                analysisId);
            return;
        }

        if (string.IsNullOrEmpty(driveId) || string.IsNullOrEmpty(itemId))
        {
            _logger.LogWarning(
                "Cannot enqueue RAG indexing job for analysis {AnalysisId}: missing DriveId or ItemId",
                analysisId);
            return;
        }

        // Phase 2 refactor (upload-indexing centralization): delegate to centralized helper.
        // Original idempotency key was tenant:document scoped; helper's standard is
        // rag-index-{driveId}-{itemId} which is the wider, drive+item canonical form.
        // Same non-fatal try/catch + WARN logging is enforced inside the helper.
        var request = new PostUploadIndexingRequest(
            TenantId: tenantId,
            DriveId: driveId,
            ItemId: itemId,
            FileName: string.Empty,
            FileSizeBytes: null,
            ContentType: null,
            DocumentId: documentId,
            ParentEntity: null,
            Source: "AnalysisOrchestration",
            CorrelationId: analysisId);

        // App-only path: re-indexing after AI analysis. Originally an MI-uploaded file path
        // (writer-identity rule per sdap-auth-patterns.md Pattern 4).
        await _postUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync(request, cancellationToken);
    }

    /// <summary>
    /// FR-13 (ai-advanced-capabilities-agreements-r1 task 050) — persists the assembled Review Summary
    /// Memo to <c>sprk_analysisoutput</c> via the SAME <see cref="IAnalysisDataverseService.CreateAnalysisOutputAsync"/>
    /// KEEP-list path <see cref="StoreDocumentProfileOutputsAsync"/> already uses. No new entity: the
    /// memo's structured header (<see cref="ReviewMemoDocument.SchemaVersion"/>/<see cref="ReviewMemoDocument.OverallRisk"/>/
    /// <see cref="ReviewMemoDocument.SectionCount"/>) travels alongside the section array in ONE JSON
    /// body (<c>sprk_value</c>) — everything a later reader needs, self-contained per ADR-015 (the memo
    /// is the ONLY review artifact that survives <c>DELETE /sessions</c>; it carries no Cosmos/ledger
    /// back-reference of any kind).
    /// </summary>
    /// <remarks>
    /// <b>Schema note</b>: <c>sprk_analysisoutput.sprk_value</c> (Multiline Text) was ADDED by this task
    /// (2026-07-31, via Dataverse Web API + <c>PublishXml</c>) — the column did not previously exist on
    /// the live table even though this class's <see cref="AnalysisOutputEntity.Value"/> →
    /// <c>sprk_value</c> write path predates this task. Both existing callers
    /// (<see cref="StoreDocumentProfileOutputsAsync"/> here and <c>AppOnlyAnalysisService</c>) wrap the
    /// create in a best-effort try/catch that SWALLOWED the resulting Dataverse fault as a warning, so
    /// the gap was latent rather than a visible failure. Adding the column is a pre-existing-bug fix
    /// that benefits those callers too, not scope introduced by the memo feature. See task 050 execution
    /// notes §Audit for the full trace (CLAUDE.md §6.5 Path C — completing an already-coded contract,
    /// not an ADR conflict).
    /// </remarks>
    /// <param name="analysisId">The <c>sprk_analysis</c> GUID to persist the memo under (sentinel-aware
    /// resolution happens in the caller — <c>ReviewMemoEndpoints.GenerateReviewMemo</c>).</param>
    /// <param name="memo">The assembled, self-contained memo (see <see cref="ReviewMemoAssembler"/>).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The new <c>sprk_analysisoutputid</c>.</returns>
    /// <param name="requestedBy">Task 146 c1-r1 (owner round 13 item 9): the person who generated the memo, recorded on
    /// the app-only output row as its creator person.</param>
    public async Task<Guid> PersistReviewMemoAsync(
        Guid analysisId,
        ReviewMemoDocument memo,
        CancellationToken cancellationToken,
        Sprk.Bff.Api.Services.Dataverse.RecordRequester? requestedBy = null)
    {
        ArgumentNullException.ThrowIfNull(memo);

        // Task 146: the memo carries the analysis's content, so it is owned like its analysis (record-first from it —
        // the named Secure team for an analysis of a secure record). A refusal writes nothing and throws in this
        // method's contract; a Dataverse fault propagates unchanged.
        var owner = await _ownership.ResolveOwnerAsync(
            new Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext
            {
                TargetEntityLogicalName = "sprk_analysis",
                TargetRecordId = analysisId,
                RequestedBy = requestedBy,
            },
            cancellationToken);
        if (!owner.IsOwned)
        {
            throw new Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException("sprk_analysisoutput", owner);
        }

        var json = JsonSerializer.Serialize(memo);

        var output = new AnalysisOutputEntity
        {
            Name = ReviewMemoOutputName,
            Value = json,
            AnalysisId = analysisId,
            // OutputTypeId intentionally left null: a sprk_aioutputtype row was seeded (task 050
            // notes), but its GUID is environment-specific data, not portable C# — hardcoding it here
            // would 400 in any org that doesn't happen to share the same GUID. Categorization by
            // sprk_name (below) is env-portable.
            //
            // Still deferred after R8 §GAPS-5 Phase 4 (2026-09-07), deliberately. Wiring the by-code
            // ("REVMEMO") resolver would add a new IAnalysisDataverseService method whose only benefit
            // is protecting a FUTURE rename — and "future flexibility" is exactly what CLAUDE.md §11
            // rejects as a justification for new surface. The present hazard is instead handled where
            // it actually bites: ReviewMemoOutputName documents the name/key coupling and
            // ReviewMemoOutputNameGuardTests makes a silent change impossible. Revisit when a second
            // output type needs the same treatment, or when rows exist and a rename is genuinely wanted.
            OutputTypeId = null,
            OwningTeamId = owner.OwningTeamId, // task 146
            CreatedByPersonId = owner.CreatedByPerson, // task 146 c1-r1
        };

        var outputId = await _analysisService.CreateAnalysisOutputAsync(output, cancellationToken);

        _logger.LogInformation(
            "Persisted Review Summary Memo output {OutputId} for analysis {AnalysisId} ({SectionCount} sections, overallRisk={OverallRisk})",
            outputId, analysisId, memo.SectionCount, memo.OverallRisk);

        return outputId;
    }

    /// <summary>
    /// Display name for the persisted row — and, because <c>OutputTypeId</c> is null, ALSO the lookup
    /// key <see cref="GetReviewMemoWithMetadataAsync"/> matches on. Those two roles being one string is
    /// the hazard: changing it orphans every existing row, and the read then returns "not generated
    /// yet" — a silent wrong answer, not an error.
    /// <para>
    /// Renamed "Review Summary Memo" → "Review Summary" on 2026-09-07 (R8 §GAPS-5 Phase 4). "Memo"
    /// collided with <c>sprk_memo</c>, the first-class Notepad entity, whose supported parents gained
    /// <c>sprk_agreement</c> on 2026-08-25 — so one agreement could carry both a Notepad memo and a
    /// "Summary Memo" meaning unrelated things. The rename was free: <c>sprk_analysisoutput</c> was
    /// queried before the change and held ZERO rows under the old name (the whole table had one row,
    /// named "Too Long Didn't Read"), because nothing has ever called the POST that writes them.
    /// </para>
    /// <para>
    /// <b>Before changing this string again, re-run that check.</b> Once rows exist the rename stops
    /// being free and needs either a data migration or the by-code lookup described on
    /// <see cref="PersistReviewMemoAsync"/>. <c>ReviewMemoOutputNameGuardTests</c> pins this value so
    /// the change cannot be made silently.
    /// </para>
    /// </summary>
    internal const string ReviewMemoOutputName = "Review Summary";

    /// <summary>
    /// FR-14 (ai-advanced-capabilities-agreements-r1 task 051) — the Review Summary Memo READ path.
    /// Reads the MOST RECENT persisted memo for <paramref name="analysisId"/> (via the new
    /// <see cref="IAnalysisDataverseService.GetLatestAnalysisOutputByNameAsync"/> — the smallest read
    /// extension of 050's endpoint family, per project CLAUDE.md §10) plus the analysis/document display
    /// names, so BOTH the "Generate memo" (.docx) and "Email memo" toolbar actions render from the SAME
    /// persisted record (render-from-persisted, the binding project constraint — exports ≡ the durable
    /// artifact). Returns <c>null</c> when no memo has been generated yet (a malformed/undeserializable
    /// persisted value is also treated as absent, logged as a warning — never surfaced as a 500).
    /// </summary>
    public async Task<ReviewMemoReadResult?> GetReviewMemoWithMetadataAsync(
        Guid analysisId,
        CancellationToken cancellationToken)
    {
        var output = await _analysisService.GetLatestAnalysisOutputByNameAsync(analysisId, ReviewMemoOutputName, cancellationToken);
        if (string.IsNullOrEmpty(output?.Value))
        {
            return null;
        }

        ReviewMemoDocument? memo;
        try
        {
            memo = JsonSerializer.Deserialize<ReviewMemoDocument>(output.Value);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex,
                "Failed to deserialize the persisted Review Summary Memo for analysis {AnalysisId} — treating as not-yet-generated.",
                analysisId);
            return null;
        }

        if (memo is null)
        {
            return null;
        }

        var analysis = await _analysisService.GetAnalysisAsync(analysisId.ToString(), cancellationToken);
        string? documentName = null;
        if (analysis is not null && analysis.DocumentId != Guid.Empty)
        {
            var document = await _documentService.GetDocumentAsync(analysis.DocumentId.ToString(), cancellationToken);
            documentName = document?.Name;
        }

        return new ReviewMemoReadResult(memo, analysis?.Name, documentName);
    }
}
