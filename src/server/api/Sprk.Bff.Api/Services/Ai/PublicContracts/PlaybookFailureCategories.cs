using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r2, issue #3615 (spec FR-05, FR-13; NFR-05, NFR-07; ADR-015, ADR-019).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: NodeErrorCodes (the node executors' error codes), the run record's sprk_errorcode column (task 005), the detached run's
//     PlaybookRunReasonCodes. Nothing turns any of them into something a model or a user can act on.
//   Extension: no existing type maps codes to advice; the codes are stable constants in three places, so the one map lives beside them in
//     PublicContracts, which the MCP tool may name (ADR-013). No Dataverse column: the category is derived at read time from the stored code.
//   Cost of doing nothing: a failed run reads "failed" and nothing else, so Copilot suggests a retry for a fault that a retry cannot fix.
// =====================================================================================================================

/// <summary>
/// The closed set of failure categories a failed playbook run reports, and the one map from a stored failure code to a category. A category
/// is a short, non-sensitive word: never exception text, never a node's own message (NFR-07).
/// </summary>
public static class PlaybookFailureCategories
{
    /// <summary>The playbook is set up wrongly (missing action, tool or model; a bad definition; a feature switched off). A retry cannot fix it.</summary>
    public const string Configuration = "configuration";

    /// <summary>A temporary condition (a timeout, throttling, a dependency fault, a stop). Starting the run again may succeed.</summary>
    public const string Transient = "transient";

    /// <summary>Spaarke was refused access, or the caller's access ended.</summary>
    public const string Access = "access";

    /// <summary>A document or other input could not be read or used.</summary>
    public const string Input = "input";

    /// <summary>The cause is not one Spaarke can classify (no code, an unlisted code, or one a retry does not reliably fix).</summary>
    public const string Unknown = "unknown";

    /// <summary>The prefix of the run record's code for a run that stopped because a node failed.</summary>
    public const string NodeFailedPrefix = "playbook_node_failed";

    /// <summary>The run record's code for a run that did not start because its playbook has an active step that was removed from the product.</summary>
    public const string RemovedStepCode = "playbook_has_removed_step";

    /// <summary>#5051: the run record's code for a run that stopped because its document has no text a playbook can use.</summary>
    public const string DocumentUnreadableCode = "playbook_document_unreadable";

    /// <summary>
    /// #5051: the run record's code for a run that stopped because storage or the text extraction failed on its document. Reads as
    /// <see cref="Unknown"/>: an outage and a damaged file are reported alike, so neither "retry" nor "fix the document" is certain.
    /// </summary>
    public const string DocumentReadFailedCode = "playbook_document_read_failed";

    private const int NodeCodeMaxChars = 64;

    private static readonly Regex SafeNodeCode = new("^[A-Za-z0-9_.-]{1,64}$", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    /// <summary>The closed set, for tests and validation.</summary>
    public static IReadOnlyList<string> All { get; } = [Configuration, Transient, Access, Input, Unknown];

    /// <summary>
    /// The run record's failure code for a run that stopped because a node failed: <c>playbook_node_failed</c>, plus the node's own error
    /// code (<c>NodeErrorCodes</c> value) after a colon when it is a plain code. The run's stored <c>sprk_errorcode</c> carries it, because
    /// the node row has no code column. A node code that is not a plain token (it could be tool output) is dropped, never stored.
    /// </summary>
    public static string NodeFailedCode(string? nodeErrorCode) =>
        !string.IsNullOrEmpty(nodeErrorCode) && nodeErrorCode.Length <= NodeCodeMaxChars && SafeNodeCode.IsMatch(nodeErrorCode)
            ? $"{NodeFailedPrefix}:{nodeErrorCode}"
            : NodeFailedPrefix;

    /// <summary>
    /// The category of a failure code: a node error code (<c>NodeErrorCodes</c>), a run record code (<c>sprk_errorcode</c>, with or without
    /// the node code after <c>playbook_node_failed:</c>) or a detached run reason code (<see cref="PlaybookRunReasonCodes"/>). Always one of
    /// <see cref="All"/>; a null, empty or unknown code is <see cref="Unknown"/>.
    /// </summary>
    public static string FromCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return Unknown;
        }

        var trimmed = code.Trim();
        if (trimmed.StartsWith(NodeFailedPrefix + ":", StringComparison.Ordinal))
        {
            return FromCode(trimmed[(NodeFailedPrefix.Length + 1)..]);
        }

        // An ADR-032 kill switch ("ai.<feature>.disabled"): the feature is switched off for this tenant.
        if (trimmed.StartsWith("ai.", StringComparison.Ordinal) && trimmed.EndsWith(".disabled", StringComparison.Ordinal))
        {
            return Configuration;
        }

        return trimmed switch
        {
            // The node's own configuration: the action, tool or handler it names is missing, or the node does not validate.
            NodeErrorCodes.InvalidConfiguration
                or NodeErrorCodes.ValidationFailed
                or NodeErrorCodes.MissingTool
                or NodeErrorCodes.ToolHandlerNotFound
                or NodeErrorCodes.ConditionError
                or NodeErrorCodes.TemplateError
                or NodeErrorCodes.AgentFeatureDisabled
                or ToolErrorCodes.InvalidConfiguration
                or ToolErrorCodes.ValidationFailed
                or "playbook_has_no_nodes"
                or RemovedStepCode
                or "legacy_requires_http_context"
                // An intake run: its harness, or the AI it needs, is switched off or not set up.
                or "intake.harness_disabled"
                or "intake.ai_disabled"
                or "intake.harness_contract"
                // A workflow run: its workflow is switched off, broke its own declaration, or its stored run is not one it can go on from.
                or DurableRunCodes.WorkflowDisabled
                or DurableRunCodes.StepContract
                or DurableRunCodes.ResultNotAccepted
                or DurableRunCodes.StateNotSound
                or DurableRunCodes.ArgumentsChanged
                or DurableRunCodes.RecordMismatch
                or PlaybookRunReasonCodes.Unavailable => Configuration,

            // Temporary: a timeout, throttling, a dependency fault, back-pressure, or the run was stopped (a shutdown). The shared values of
            // NodeErrorCodes and ToolErrorCodes (TIMEOUT, CANCELLED) are listed once, through NodeErrorCodes.
            NodeErrorCodes.Timeout
                or NodeErrorCodes.Cancelled
                or NodeErrorCodes.AgentConcurrencyExceeded
                or ToolErrorCodes.RateLimitExceeded
                or ToolErrorCodes.DependencyUnavailable
                // An intake run that ran out of attempts, or whose next step could not be queued.
                or "intake.retries_exhausted"
                or "intake.processing_failed"
                or "intake.enqueue_failed"
                or "intake.triage_trigger_not_queued"
                or "intake.approval_trigger_not_queued"
                // A workflow run that could not ask or read something it needs, or whose delivery failed.
                or DurableRunCodes.AccessNotChecked
                or DurableRunCodes.ArgumentsNotReadable
                or DurableRunCodes.ProcessingFailed
                or PlaybookRunReasonCodes.HostStopping
                or PlaybookRunReasonCodes.NotAccepted
                or PlaybookRunReasonCodes.RunLimit
                or PlaybookRunReasonCodes.TimedOut => Transient,

            // Refused: the caller's delegated access could not be obtained or ended; or a node evaluated as the run's user had no
            // user, or Dataverse refused it (#4179).
            PlaybookRunReasonCodes.AuthUnavailable
                or PlaybookRunReasonCodes.AuthExpired
                or DurableRunCodes.AccessRefused
                or NodeErrorCodes.QueryNoRunUser
                or NodeErrorCodes.QueryNoReadAccess
                or NodeErrorCodes.QueryIdentityRefused
                or NodeErrorCodes.MembershipNoRunUser => Access,

            // The input the node needs is missing or unusable.
            ToolErrorCodes.InvalidContent
                or DocumentUnreadableCode
                // An intake run whose content is not usable, or is not a request.
                or "intake.content_invalid"
                or "intake.not_an_intake_request"
                or "EVIDENCE_REQUIRED" => Input,

            // The run failed, and nothing says why: the general code.
            PlaybookRunReasonCodes.Failed => Unknown,

            // Deliberately unknown (a retry mostly fails the same way, or the meaning is unclear): MODEL_ERROR (malformed model JSON or any
            // model exception, content-filter rejections included), playbook.run-time-limit (a run that hit the 50-minute cap hits it again),
            // INTERNAL_ERROR and DEPENDENCY_FAILED (a dependency node's own failure carries the cause, not this code), DocumentReadFailedCode.
            _ => Unknown,
        };
    }
}
