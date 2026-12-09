using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Agreements;

// =====================================================================================================================
// specialist-legal-agents-contracts-r2 task 020 (spec FR-02, FR-06, FR-07, FR-13, FR-16, NFR-01; ADR-013, ADR-015, ADR-039).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10): a thin MCP adapter over IContractReviewAi.ReadAsCallerAsync on the /mcp/legal-operations
// host; no package, no DI registration, no background work, no Services/Ai type outside PublicContracts.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: spaarke_get_playbook_run (the status tool of a playbook run) and McpLongRunning.Status (the shared status shape).
//   Extension: a playbook run's view has no per-position outcomes and no review id or route code; the review's read is the run store's own
//     owner-checked review read (PlaybookRunRecordStore.GetOwnedReviewRunDetailAsync), behind the same seam as the start.
//   Cost of doing nothing: the review's outcomes could not be read back (FR-07 fails), and the start's runId would lead nowhere.
// =====================================================================================================================

/// <summary>
/// <c>spaarke_get_agreement_review</c> (FR-02, FR-07): the state of a review the signed-in caller started with <c>spaarke_review_agreement</c>:
/// pending or running (call again), failed (a closed code), cancelled, or completed with the outcome of EVERY position in force. Read-only.
/// Profile-governed (FR-16).
/// </summary>
/// <remarks>
/// <para><b>Only the starter reads it.</b> The owner check is the run store's query, reached through <see cref="IContractReviewAi.ReadAsCallerAsync"/>
/// with exactly <c>IHttpContextAccessor.HttpContext</c>: another caller's review, an unknown id and a run that is not a general contract review are
/// the one uniform not-found (no existence oracle).</para>
/// <para><b>Result.</b> <c>structuredContent</c> is <c>{ runId, status, progress?, result }</c> with <c>result</c> =
/// <c>{ reviewId, routeCode, routeCodeDisplay, contractType, side, outcome, failureCode?, positionCount, positions: [{ topicId, outcome }] }</c>
/// (ADR-015: ids and closed codes, never position or document text). <c>positions</c> is empty until the review is completed; a completed review has
/// exactly one entry per position in force.</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
[McpProfileGoverned]
internal sealed class GetAgreementReviewTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_get_agreement_review";

    internal const string RunIdArgument = "runId";

    /// <summary>A status read that faulted: this host's own code.</summary>
    internal const string GetFailedReasonCode = "contract.review-read-failed";

    internal static McpToolError GetFailed { get; } =
        new(GetFailedReasonCode, "The agreement review could not be read right now. Try again shortly.", StatusCodes.Status503ServiceUnavailable);

    /// <summary>The longest failure code passed through, in characters (an existing run failure code is short).</summary>
    private const int FailureCodeMaxChars = 64;

    internal const string Description =
        "Use for: the status and outcome of an agreement review the signed-in user started with spaarke_review_agreement. Needs the runId that "
        + "spaarke_review_agreement returned. A review that is still running says so: call this again shortly. A completed review gives the review "
        + "id, the route code to show the user, and the outcome of every one of the user's positions for that practice and side "
        + "(meets, meets_clause_absent, deviates_edited, deviates_refused, deviates_unplaceable). A failed review gives a closed code and can be "
        + "started again. Not for: starting a review (use spaarke_review_agreement); reading the document or a position's wording.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [RunIdArgument] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The runId (a GUID) that spaarke_review_agreement returned.",
            },
        },
        ["required"] = new JsonArray(RunIdArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            GetAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Get an agreement review",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
            });

        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = 1 when a review was returned).</summary>
    internal static Task<CallToolResult> GetAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        IContractReviewAi reviews,
        TimeProvider time,
        ILogger<GetAgreementReviewTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, reviews, logger, cancellationToken),
            result => result.IsError == true ? 0 : 1);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        IContractReviewAi reviews,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read.
        if (!PlanAndLookupToolSupport.HasCaller(http) || string.IsNullOrEmpty(CallerResolution.ResolveObjectId(http!.User)))
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!DocumentToolSupport.TryReadStringArguments(arguments, ToolName, [RunIdArgument], http, out var values, out var argumentError))
        {
            return argumentError!;
        }

        if (!Guid.TryParse(values[0], out var runId) || runId == Guid.Empty)
        {
            return DocumentToolSupport.Failure(
                new McpToolError(DocumentToolSupport.InvalidIdReasonCode, $"'{RunIdArgument}' must be the run's id (a GUID).", StatusCodes.Status400BadRequest), http);
        }

        ContractReviewView? review;
        try
        {
            review = await reviews.ReadAsCallerAsync(http!, runId, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // ADR-015: the exception type only. A fault is "could not answer", never the not-found.
            logger.LogWarning("MCP tool {ToolName}: the read faulted ({ExceptionType}).", ToolName, ex.GetType().Name);
            return DocumentToolSupport.Failure(GetFailed, http);
        }

        // Another caller's review, an unknown id and a run that is not a contract review: the one uniform not-found (no existence oracle).
        return review is null ? DocumentToolSupport.Failure(DocumentToolSupport.NotFound, http) : StatusResult(review);
    }

    /// <summary>The status result for a review (pure): <see cref="McpLongRunning.Status"/> with the slim result and one text line.</summary>
    internal static CallToolResult StatusResult(ContractReviewView review)
    {
        var (state, outcome) = review.State switch
        {
            ContractReviewState.Pending => (McpRunState.Queued, "pending"),
            ContractReviewState.Running => (McpRunState.Running, "running"),
            ContractReviewState.Completed => (McpRunState.Completed, "completed"),
            ContractReviewState.Cancelled => (McpRunState.Failed, "cancelled"),
            _ => (McpRunState.Failed, "failed"),
        };

        var failureCode = outcome == "failed" ? Short(review.FailureCode) : null;
        var positions = review.State == ContractReviewState.Completed
            ? review.Outcomes.Select(o => new PositionResult(o.TopicId, o.Outcome)).ToList()
            : [];
        var identity = $"{review.ReviewId} {review.RouteCodeDisplay}";
        var sentence = outcome switch
        {
            "pending" => $"The agreement review {identity} is queued.",
            "running" => $"The agreement review {identity} is still running.",
            "completed" => $"The agreement review {identity} completed: {CountsSentence(positions)}",
            "cancelled" => $"The agreement review {identity} was stopped before it finished; start it again if it is still needed.",
            _ => $"The agreement review {identity} failed" + (failureCode is null ? "." : $" ({failureCode}); start it again if it is still needed."),
        };

        var body = new ReviewResult(
            review.ReviewId, review.RouteCode, review.RouteCodeDisplay, review.ContractType, review.Side, outcome, failureCode, positions.Count, positions);
        var line = McpText.SingleLine(sentence + (state is McpRunState.Queued or McpRunState.Running ? $" Call {ToolName} again shortly." : string.Empty));
        return McpLongRunning.Status(review.RunId.ToString("D"), state, progress: null, body, line);
    }

    /// <summary>One line of counts by outcome code, in the closed order; a code outside the set is counted as <c>other</c> (a result never carries free text).</summary>
    internal static string CountsSentence(IReadOnlyList<PositionResult> positions)
    {
        if (positions.Count == 0)
        {
            return "no positions.";
        }

        string[] order =
        [
            AgreementPositionOutcomeCodes.Meets,
            AgreementPositionOutcomeCodes.MeetsClauseAbsent,
            AgreementPositionOutcomeCodes.DeviatesEdited,
            AgreementPositionOutcomeCodes.DeviatesRefused,
            AgreementPositionOutcomeCodes.DeviatesUnplaceable,
        ];
        var parts = order
            .Select(code => (Code: code, Count: positions.Count(p => string.Equals(p.Outcome, code, StringComparison.Ordinal))))
            .Where(x => x.Count > 0)
            .Select(x => $"{x.Count} {x.Code}")
            .ToList();
        var other = positions.Count(p => !order.Contains(p.Outcome, StringComparer.Ordinal));
        if (other > 0)
        {
            parts.Add($"{other} other");
        }

        return $"{positions.Count} positions ({string.Join(", ", parts)}).";
    }

    private static string? Short(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var line = McpText.SingleLine(value).Trim();
        return line.Length > FailureCodeMaxChars ? line[..FailureCodeMaxChars] : line;
    }

    /// <summary>One position's outcome: its topic id and a closed outcome code.</summary>
    internal sealed record PositionResult(string TopicId, string Outcome);

    /// <summary>The <c>result</c> of a status: what the model may see (ADR-015: ids, codes and counts).</summary>
    internal sealed record ReviewResult(
        string ReviewId,
        string RouteCode,
        string RouteCodeDisplay,
        string ContractType,
        string Side,
        string Outcome,
        string? FailureCode,
        int PositionCount,
        IReadOnlyList<PositionResult> Positions);
}
