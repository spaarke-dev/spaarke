using Sprk.Bff.Api.Models.Ai;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Manages transient working document state during analysis refinement.
/// Handles Dataverse updates and SPE storage operations.
/// </summary>
public interface IWorkingDocumentService
{
    /// <summary>
    /// Update working document in Dataverse as chunks stream in.
    /// Uses optimistic concurrency to avoid conflicts.
    /// </summary>
    /// <param name="analysisId">The analysis record ID.</param>
    /// <param name="content">Current working document content.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task UpdateWorkingDocumentAsync(
        Guid analysisId,
        string content,
        CancellationToken cancellationToken);

    /// <summary>
    /// spaarkeai-mcp-bff-api-r2 task 037 review F-A: the same <c>sprk_workingdocument</c> write as
    /// <see cref="UpdateWorkingDocumentAsync"/>, but it REPORTS a failure instead of only logging it, so the final save of a run can skip
    /// the finalize when its content was not written. <see cref="UpdateWorkingDocumentAsync"/> keeps its swallow-and-log behaviour for its
    /// streaming callers.
    /// </summary>
    /// <param name="analysisId">The analysis record ID.</param>
    /// <param name="content">The working document content (the caller keeps it within the column's limit).</param>
    /// <param name="cancellationToken">Cancellation token; a cancelled write throws.</param>
    /// <returns><c>true</c> when the content was written; <c>false</c> when the write failed (logged with the exception type only).</returns>
    Task<bool> TryUpdateWorkingDocumentAsync(
        Guid analysisId,
        string content,
        CancellationToken cancellationToken);

    /// <summary>
    /// Marks the analysis Completed: writes its own workflow status (<c>sprk_analysisstatus</c> = Completed, as an
    /// <c>OptionSetValue</c>) and <c>sprk_completedon</c> (UTC now). It does NOT write <c>statuscode</c> or <c>statecode</c>, so the
    /// record stays active and editable. The token counts are logged, not stored.
    /// </summary>
    /// <param name="analysisId">The analysis record ID.</param>
    /// <param name="inputTokens">Input token count.</param>
    /// <param name="outputTokens">Output token count.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> when the analysis was marked Completed; <c>false</c> when the write failed (logged with the exception type only).</returns>
    Task<bool> FinalizeAnalysisAsync(
        Guid analysisId,
        int inputTokens,
        int outputTokens,
        CancellationToken cancellationToken);

    /// <summary>
    /// Marks a run that finished but produced no content by design (for example, side-effect nodes only): writes ONLY
    /// <c>sprk_completedon</c> (UTC now). <c>sprk_analysisstatus</c> stays as it was (it is not set to Completed: there is no result),
    /// and <c>statuscode</c>/<c>statecode</c> are not written. The results reader reads the set completion time as "the run finished
    /// and had nothing to save", as opposed to a save that failed.
    /// </summary>
    /// <returns><c>true</c> when written; <c>false</c> when the write failed (logged with the exception type only).</returns>
    Task<bool> CompleteWithoutOutputAsync(Guid analysisId, CancellationToken cancellationToken);

    // unified-access-control-r2 task 162 (owner round 10 item 1): SaveToSpeAsync was DELETED with its only
    // caller, POST /api/ai/analysis/{analysisId}/save (no caller in the repo, not in any published API description).

    /// <summary>
    /// Create a new working version record for version history.
    /// Called periodically during analysis refinement.
    /// </summary>
    /// <param name="analysisId">The analysis record ID.</param>
    /// <param name="content">Version content.</param>
    /// <param name="tokenDelta">Token change from previous version.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Created version ID.</returns>
    Task<Guid> CreateWorkingVersionAsync(
        Guid analysisId,
        string content,
        int tokenDelta,
        CancellationToken cancellationToken);

    // task 064 (ADR-040 Path A, spec §13.5 / FR-22): UpdateChatHistoryAsync (persisting chat
    // history JSON to sprk_analysis.sprk_chathistory) was removed here. Task 062 confirmed the
    // per-turn write in ChatEndpoints.SendMessage was the last production caller; task 064's
    // hand-trace confirmed the last reader (AnalysisDocumentLoader.GetOrReloadFromDataverseAsync)
    // was removed in the same task, so the write was provably dead. See
    // notes/task-064-chathistory-read-drop.md.
}
