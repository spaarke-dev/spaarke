using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Manages working document persistence to Dataverse during and after analysis.
/// </summary>
/// <remarks>
/// unified-access-control-r2 task 162 (owner round 10 item 1): SaveToSpeAsync — the app-only SharePoint
/// Embedded upload of an analysis's working document, and this class's only use of SpeFileStore and
/// IServiceProvider — was DELETED with its only caller, POST /api/ai/analysis/{analysisId}/save.
/// </remarks>
public class WorkingDocumentService : IWorkingDocumentService
{
    private readonly IGenericEntityService _genericEntityService;
    private readonly AnalysisOptions _options;
    private readonly ILogger<WorkingDocumentService> _logger;
    private readonly TimeProvider _timeProvider;

    private readonly Dictionary<Guid, int> _versionCounters = new();

    public WorkingDocumentService(
        IGenericEntityService genericEntityService,
        IOptions<AnalysisOptions> options,
        ILogger<WorkingDocumentService> logger,
        TimeProvider? timeProvider = null)
    {
        _genericEntityService = genericEntityService;
        _options = options.Value;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task UpdateWorkingDocumentAsync(
        Guid analysisId,
        string content,
        CancellationToken cancellationToken)
    {
        _logger.LogDebug("Persisting working document for analysis {AnalysisId}, {ContentLength} chars",
            analysisId, content.Length);

        try
        {
            var fields = new Dictionary<string, object>
            {
                [WorkingDocumentColumn] = content
            };

            await _genericEntityService.UpdateAsync(AnalysisEntity, analysisId, fields, cancellationToken);
        }
        catch (Exception ex)
        {
            // Log but don't throw — streaming should continue even if a periodic save fails.
            // The run's final save (AnalysisResultPersistence.SaveResultAsync, through TryUpdateWorkingDocumentAsync) is the critical one.
            _logger.LogWarning(ex,
                "Failed to persist working document for analysis {AnalysisId} ({ContentLength} chars)",
                analysisId, content.Length);
        }
    }

    /// <summary>Outcome code logged when <see cref="TryUpdateWorkingDocumentAsync"/> fails.</summary>
    internal const string WriteFailedOutcome = "analysis_working_document_write_failed";

    /// <inheritdoc />
    public async Task<bool> TryUpdateWorkingDocumentAsync(
        Guid analysisId,
        string content,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            var fields = new Dictionary<string, object>
            {
                [WorkingDocumentColumn] = content
            };

            await _genericEntityService.UpdateAsync(AnalysisEntity, analysisId, fields, cancellationToken);
            return true;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // ADR-015: the exception type only. A Dataverse validation message may quote the value it refused, and the value is the
            // run's output.
            _logger.LogWarning(
                "Working document write failed - Outcome: {Outcome}, AnalysisId: {AnalysisId}, ContentLength: {ContentLength}, ErrorType: {ErrorType}",
                WriteFailedOutcome, analysisId, content.Length, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Outcome code logged when <see cref="FinalizeAnalysisAsync"/> fails.</summary>
    internal const string FinalizeFailedOutcome = "analysis_finalize_failed";

    /// <summary>The Dataverse logical name of the analysis table.</summary>
    internal const string AnalysisEntity = "sprk_analysis";

    /// <summary>The analysis's working document column.</summary>
    internal const string WorkingDocumentColumn = "sprk_workingdocument";

    /// <summary>
    /// The analysis's own workflow Picklist (0 Draft, 1 In Progress, 2 Completed, 3 Closed, 4 On Hold, 5 Cancelled, 6 Archived). Not the
    /// system <c>statuscode</c>/<c>statecode</c>: those are never written here, so a finalized analysis stays active and editable.
    /// </summary>
    internal const string AnalysisStatusColumn = "sprk_analysisstatus";

    /// <summary><see cref="AnalysisStatusColumn"/> value "Completed".</summary>
    internal const int AnalysisStatusCompleted = 2;

    /// <summary>The analysis's completion time (a DateTime column, UTC).</summary>
    internal const string CompletedOnColumn = "sprk_completedon";

    /// <inheritdoc />
    public async Task<bool> FinalizeAnalysisAsync(
        Guid analysisId,
        int inputTokens,
        int outputTokens,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Finalizing analysis {AnalysisId}: {InputTokens} input, {OutputTokens} output tokens",
            analysisId, inputTokens, outputTokens);

        // The SDK Entity path types its values: a Picklist takes an OptionSetValue (a plain int throws InvalidCastException),
        // a DateTime column takes a DateTime. statuscode and statecode are deliberately not written (issue #3757).
        return await WriteCompletionAsync(
            analysisId,
            new Dictionary<string, object>
            {
                [AnalysisStatusColumn] = new OptionSetValue(AnalysisStatusCompleted),
                [CompletedOnColumn] = _timeProvider.GetUtcNow().UtcDateTime
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> CompleteWithoutOutputAsync(Guid analysisId, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Completing analysis {AnalysisId} with no output (completion time only)", analysisId);

        // Only the completion time: the status is NOT set to Completed, so a run that produced nothing by design is told apart
        // from one whose save failed (the results reader reads a set sprk_completedon as "the run finished").
        return WriteCompletionAsync(
            analysisId,
            new Dictionary<string, object> { [CompletedOnColumn] = _timeProvider.GetUtcNow().UtcDateTime },
            cancellationToken);
    }

    private async Task<bool> WriteCompletionAsync(Guid analysisId, Dictionary<string, object> fields, CancellationToken cancellationToken)
    {
        try
        {
            await _genericEntityService.UpdateAsync(AnalysisEntity, analysisId, fields, cancellationToken);
            return true;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // ADR-015: the exception type only.
            _logger.LogWarning(
                "Analysis finalize failed - Outcome: {Outcome}, AnalysisId: {AnalysisId}, ErrorType: {ErrorType}",
                FinalizeFailedOutcome, analysisId, ex.GetType().Name);
            return false;
        }
    }

    // task 064 (ADR-040 Path A, spec §13.5 / FR-22): UpdateChatHistoryAsync impl removed — see
    // IWorkingDocumentService.cs for the removal rationale.

    /// <inheritdoc />
    public Task<Guid> CreateWorkingVersionAsync(
        Guid analysisId,
        string content,
        int tokenDelta,
        CancellationToken cancellationToken)
    {
        if (!_versionCounters.TryGetValue(analysisId, out var versionNumber))
        {
            versionNumber = 0;
        }
        versionNumber++;
        _versionCounters[analysisId] = versionNumber;

        if (versionNumber > _options.MaxWorkingVersions)
        {
            _logger.LogDebug("Max versions ({MaxVersions}) reached for analysis {AnalysisId}, skipping version creation",
                _options.MaxWorkingVersions, analysisId);
            return Task.FromResult(Guid.Empty);
        }

        _logger.LogDebug("Creating working version {VersionNumber} for analysis {AnalysisId}",
            versionNumber, analysisId);

        return Task.FromResult(Guid.NewGuid());
    }
}
