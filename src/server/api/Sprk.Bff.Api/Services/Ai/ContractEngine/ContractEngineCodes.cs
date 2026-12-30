using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>
/// The closed codes of the contract agents' engine operations (specialist-legal-agents-contracts-r2 task 014 part B): returned by the
/// dispatch service, used as a job's poison reason and logged. Closed text only: never content, a name from a message or an exception
/// message (ADR-015, NFR-05).
/// </summary>
public static class ContractEngineCodes
{
    // ---- dispatch: InputInvalid (nothing was written, staged or sent) ----

    /// <summary>The operation is not one of <c>ContractEngineOperations</c>.</summary>
    public const string OperationUnknown = "contract.engine_operation_unknown";

    /// <summary>The run id or the attempt is not valid.</summary>
    public const string DispatchInvalid = "contract.engine_dispatch_invalid";

    /// <summary>The run is not a contract review run (no review identity wrote it).</summary>
    public const string RunNotFound = "contract.engine_run_not_found";

    /// <summary>The review run is no longer running (completed, failed or cancelled): nothing more is dispatched for it.</summary>
    public const string RunNotRunning = "contract.engine_run_not_running";

    /// <summary>review-segment and markup read the submitted draft: its source is required.</summary>
    public const string SourceRequired = "contract.engine_source_required";

    /// <summary>Staged inputs were given to an operation that takes none (or the wrong ones).</summary>
    public const string InputsNotAllowed = "contract.engine_inputs_not_allowed";

    /// <summary>library-grid needs its topics and at least one review file; export-playbook needs its playbook and its catalogue.</summary>
    public const string InputsMissing = "contract.engine_inputs_missing";

    /// <summary>A file name is not a safe plain name (letters, digits, dot, dash, underscore; no path, no leading dot).</summary>
    public const string InputNameInvalid = "contract.engine_input_name_invalid";

    /// <summary>Two files of one folder have the same name (names are compared ignoring case).</summary>
    public const string InputNameDuplicate = "contract.engine_input_name_duplicate";

    /// <summary>A file is empty or larger than the per-file limit (library-grid and export-playbook inputs).</summary>
    public const string InputFileSize = "contract.engine_input_file_size";

    /// <summary>The inputs together are larger than the total limit (library-grid and export-playbook inputs).</summary>
    public const string InputTotalSize = "contract.engine_input_total_size";

    /// <summary>More review files, or more clauses files, than the limit.</summary>
    public const string InputTooMany = "contract.engine_input_too_many";

    // ---- dispatch: RunFailed (the parent run was ended failed with an existing failure code) ----

    /// <summary>No engine is configured on this stamp (the staging endpoint is empty): nothing was sent.</summary>
    public const string NotConfigured = "contract.engine_not_configured";

    /// <summary>The Running dispatch row could not be written, so nothing was dispatched.</summary>
    public const string RowWriteFailed = "contract.engine_row_write_failed";

    /// <summary>Staging the inputs or sending the request failed after the dispatch row was written.</summary>
    public const string DispatchFailed = "contract.engine_dispatch_failed";

    /// <summary>The dispatch row of this operation and attempt already ended (Completed, Failed or Skipped): it is not dispatched again; a second pass uses a higher attempt.</summary>
    public const string DispatchAlreadyEnded = "contract.engine_dispatch_already_ended";

    // ---- completion and timeout handlers ----

    /// <summary>A message names an operation that is not a contract operation: refused, poisoned; no run is read.</summary>
    public const string NotAContractOperation = "contract.engine_not_a_contract_operation";

    /// <summary>A message names a run that is not a contract review run (for example an intake <c>sprk_processingjob</c> id): refused, poisoned; nothing changes.</summary>
    public const string NotAReviewRun = "contract.engine_not_a_review_run";

    /// <summary>A completion names a dispatch this stamp never recorded: refused, poisoned.</summary>
    public const string NoDispatchRecorded = "contract.engine_no_dispatch_recorded";

    /// <summary>The run records cannot be reached on this stamp (the host has no run store): the message is retried.</summary>
    public const string RunStoreUnavailable = "contract.engine_run_store_unavailable";

    /// <summary>The kill switch is off: a completion is not acted on; its dispatch row is closed with this code.</summary>
    public const string Disabled = "contract.engine_disabled";

    /// <summary>
    /// No completion arrived within the hard timeout: the dispatch row is closed with this code. A redline summary whose model calls did not all finish within
    /// <see cref="ContractRedlineContinuation.SummaryTimeout"/>, or a review whose plan call did not within <see cref="ContractReviewContinuation.PlanTimeout"/>, ends its run with it too (mapped to the run's timed-out code by <see cref="RunFailureCode"/>), and nothing is stored.
    /// </summary>
    public const string Timeout = "contract.engine_timeout";

    /// <summary>The timeout message's payload is not a valid dispatch.</summary>
    public const string InvalidPayload = "contract.engine_invalid_payload";

    /// <summary>
    /// The ONE mapping from the closed code a dispatch row was ended with (or the engine's outcome) to the existing failure code the run is
    /// ended with: timeout -> <see cref="PlaybookRunReasonCodes.TimedOut"/>; kill switch off or no engine configured ->
    /// <see cref="PlaybookRunReasonCodes.Unavailable"/>; engine <c>input_invalid</c> -> <see cref="ToolErrorCodes.InvalidContent"/>; row write,
    /// staging or send failure -> <see cref="ToolErrorCodes.DependencyUnavailable"/>; anything else -> <see cref="NodeErrorCodes.InternalError"/>. The one exception is a
    /// redline refused for too many changes: it keeps its own code (<see cref="AgreementRedlineLimits.TooManyChangesFailureCode"/>) as the run's, because "start it again"
    /// would fail the same way and the status tool says so (adversarial review K1).
    /// A row closed because its parent was no longer running only reaches a run that is stale, and that reads timed out.
    /// </summary>
    public static string RunFailureCode(string? rowCode) => rowCode switch
    {
        Timeout or PlaybookRunRecordStore.ParentNotRunningCode => PlaybookRunReasonCodes.TimedOut,
        Disabled or NotConfigured or ReviewNotConfigured or ReviewProfileChanged or ReviewProfileUnavailable => PlaybookRunReasonCodes.Unavailable,
        IntakeEngineOutcomes.InputInvalid => ToolErrorCodes.InvalidContent,
        RedlineTooManyChanges => AgreementRedlineLimits.TooManyChangesFailureCode,
        RowWriteFailed or DispatchFailed or ReviewPlanFailed or ReviewJobFailed or RedlineSummaryFailed => ToolErrorCodes.DependencyUnavailable,
        _ => NodeErrorCodes.InternalError,
    };

    // ---- general contract review (task 020): why a review's own step ended its run failed. Mapped through RunFailureCode like the rest. ----

    /// <summary>The services a review's completion needs (the profile resolver, the agreement AI) are not registered on this stamp.</summary>
    public const string ReviewNotConfigured = "contract.review_not_configured";

    /// <summary>The caller's compiled profile at completion is not the one the run recorded at start (a version was activated meanwhile): the review is not built on a different profile.</summary>
    public const string ReviewProfileChanged = "contract.review_profile_changed";

    /// <summary>The starter's profile could not be resolved at completion (refused or the store could not be read).</summary>
    public const string ReviewProfileUnavailable = "contract.review_profile_unavailable";

    /// <summary>The engine reported completed but staged no <c>clauses.json</c>.</summary>
    public const string ReviewOutputMissing = "contract.review_output_missing";

    /// <summary>The run has no positions in force for its type and side at completion (it had some at start: the profile changed, or the run row is incomplete).</summary>
    public const string ReviewNoPositions = "contract.review_no_positions";

    /// <summary>The position plan could not be built (the model call failed, or its binding is not available).</summary>
    public const string ReviewPlanFailed = "contract.review_plan_failed";

    /// <summary>The position plan was refused: the model's output or the merged plan did not meet its contract.</summary>
    public const string ReviewPlanInvalid = "contract.review_plan_invalid";

    /// <summary>The review's follow-up job could not be completed on any delivery (a store or staging fault on the last one): the run is ended failed before the message is dead-lettered.</summary>
    public const string ReviewJobFailed = "contract.review_job_failed";

    // ---- redline summary (task 021): why a redline summary's own step ended its run failed. Mapped through RunFailureCode like the rest. ----

    /// <summary>The engine reported <c>markup</c> completed but staged no <c>markup.json</c>.</summary>
    public const string RedlineOutputMissing = "contract.redline_output_missing";

    /// <summary>The staged <c>markup.json</c> is not a markup-changes document this code accepts (not JSON, another schema version, a malformed change, over the size bound, or a text over its bound).</summary>
    public const string RedlineOutputInvalid = "contract.redline_output_invalid";

    /// <summary>The document carries more substantive changes than a redline summary takes (<see cref="AgreementRedlineLimits.MaxSubstantiveChanges"/>): refused, nothing summarised, so the attorney can split the review. The run keeps this code.</summary>
    public const string RedlineTooManyChanges = AgreementRedlineLimits.TooManyChangesFailureCode;

    /// <summary>The summary could not be built (the model call failed, or its binding is not available).</summary>
    public const string RedlineSummaryFailed = "contract.redline_summary_failed";

    /// <summary>The summary was refused: the model's output did not answer every change exactly once, or named a topic that is not a position, or broke a closed value. No partial summary is stored.</summary>
    public const string RedlineSummaryInvalid = "contract.redline_summary_invalid";
}

/// <summary>
/// Ends a contract engine dispatch row and, whenever the row ended Failed, the run (specialist-legal-agents-contracts-r2 task 014 part B). The
/// one place the three callers (dispatch failure, completion handler, timeout handler) share, so a row that ended Failed can never leave the
/// run Running: a lost race (<see cref="EngineNodeRunCompletion.AlreadyTerminal"/>) reads the row's stored outcome and, if it is Failed,
/// ends the run with the code mapped from the stored one (<see cref="ContractEngineCodes.RunFailureCode"/>), which is a no-op unless the run
/// is still Running.
/// </summary>
internal static class ContractEngineDispatchEnd
{
    public static async Task<EngineNodeRunCompletion> EndAsync(
        PlaybookRunRecordStore store,
        Guid runId,
        string operation,
        int attempt,
        PlaybookNodeRunOutcome outcome,
        string? rowCode,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var result = await store.CompleteEngineNodeRunAsync(runId, operation, attempt, outcome, rowCode, now, ct).ConfigureAwait(false);
        switch (result)
        {
            case EngineNodeRunCompletion.Completed when outcome == PlaybookNodeRunOutcome.Failed:
                await store.FailRunIfRunningAsync(runId, ContractEngineCodes.RunFailureCode(rowCode), now, ct).ConfigureAwait(false);
                break;

            case EngineNodeRunCompletion.ParentNotRunning:
                // The row was closed Failed because the parent is not running; a stale parent still reads Running in the store.
                await store.FailRunIfRunningAsync(runId, ContractEngineCodes.RunFailureCode(PlaybookRunRecordStore.ParentNotRunningCode), now, ct).ConfigureAwait(false);
                break;

            case EngineNodeRunCompletion.AlreadyTerminal:
                var state = await store.GetEngineRowStateAsync(runId, operation, attempt, ct).ConfigureAwait(false);
                if (state is { Outcome: PlaybookNodeRunOutcome.Failed })
                {
                    await store.FailRunIfRunningAsync(runId, ContractEngineCodes.RunFailureCode(state.ErrorCode), now, ct).ConfigureAwait(false);
                }

                break;
        }

        return result;
    }
}
