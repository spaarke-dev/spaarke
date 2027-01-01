namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>Why a workflow run was not started, is held or failed: the closed codes of the runner itself.</summary>
/// <remarks><c>PlaybookFailureCategories.FromCode</c> has a category for each code a run row can carry.</remarks>
public static class DurableRunCodes
{
    /// <summary>
    /// A start names no starter, workflow or key, not 1 to <see cref="DurableRunState.MaxDocuments"/> distinct documents, or a correlation id
    /// that is not a GUID.
    /// </summary>
    public const string StartInvalid = "durable.start_invalid";

    /// <summary>A start's documents were not accepted. One code, whatever the reason and whichever document.</summary>
    public const string DocumentsNotAccepted = "durable.documents_not_accepted";

    /// <summary>There is not exactly one team that owns such runs.</summary>
    public const string OwnerUnavailable = "durable.owner_unavailable";

    /// <summary>The run ended: the person who started it may not read every document of it now.</summary>
    public const string AccessRefused = "durable.access_refused";

    /// <summary>Whether the person who started the run may read its documents could not be checked.</summary>
    public const string AccessNotChecked = "durable.access_not_checked";

    /// <summary>The workflow is switched off (<see cref="DurableRunnerOptions"/>).</summary>
    public const string WorkflowDisabled = "durable.workflow_disabled";

    /// <summary>A step answered something its declaration does not allow.</summary>
    public const string StepContract = "durable.step_contract";

    /// <summary>A step's result is not a reference a run may store.</summary>
    public const string ResultNotAccepted = "durable.result_not_accepted";

    /// <summary>The run's stored state is not one it can go on from.</summary>
    public const string StateNotSound = "durable.state_not_sound";

    /// <summary>The run's arguments could not be read in full from its record.</summary>
    public const string ArgumentsNotReadable = "durable.arguments_not_readable";

    /// <summary>The run's arguments are not the ones it first ran with.</summary>
    public const string ArgumentsChanged = "durable.arguments_changed";

    /// <summary>The run record is not this run's.</summary>
    public const string RecordMismatch = "durable.record_mismatch";

    /// <summary>A delivery failed.</summary>
    public const string ProcessingFailed = "durable.processing_failed";
}
