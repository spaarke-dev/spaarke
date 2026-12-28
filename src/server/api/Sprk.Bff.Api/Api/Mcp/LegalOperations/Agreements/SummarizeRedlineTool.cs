using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Agreements;

// =====================================================================================================================
// specialist-legal-agents-contracts-r2 task 021 (spec FR-18, FR-02, FR-03, FR-09, FR-13, FR-15, FR-16, NFR-01; ADR-013, ADR-015, ADR-039, ADR-043).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md). A thin MCP adapter inside the BFF over IContractReviewAi
// (PublicContracts) on the /mcp/legal-operations host: no package, no DI registration (found by [McpArea]), no background work of its own (the one engine
// dispatch and the one follow-up job are the contract engine's, ADR-052), no Services/Ai type outside PublicContracts (ADR-013).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: spaarke_review_agreement (this tool's sibling: same start, same checks, same retry mechanism) and IContractReviewAi.
//   Extension: the start tool cannot be extended to take a "function" argument: its description, its closed argument set and its result are mcp-r2's pinned
//     contract for the positions review, and a redline summary is a different request with a different result. The seam IS extended (one additive method,
//     StartRedlineAsCallerAsync, over the same start); only this adapter (arguments, retry entry, result) is new.
//   Cost of doing nothing: a contracts agent has no way to ask for a summary of a counterparty's tracked changes (FR-18 fails).
// =====================================================================================================================

/// <summary>
/// <c>spaarke_summarize_redline</c> (FR-18): starts a summary of the tracked changes in one Word (.docx) agreement a counterparty sent back, measured against
/// the signed-in caller's OWN compiled positions for the practice (<c>nda</c>, <c>msa</c>, <c>svc</c>, <c>lic</c>, <c>dpa</c>) and the side the caller acts
/// for, and returns the run id and route code at once. The summary runs in the background; <c>spaarke_get_agreement_review</c> reports it (one status tool
/// for both functions). Profile-governed (FR-16) and a model-callable reversible write (NFR-06: it starts a run and writes nothing to the document;
/// idempotent with a required <c>idempotencyKey</c>).
/// </summary>
/// <remarks>
/// <para><b>Nothing is decided here.</b> The checks, their order and their closed codes are <see cref="IContractReviewAi.StartRedlineAsCallerAsync"/>'s, the
/// SAME as <c>spaarke_review_agreement</c>'s (the engine switch, the caller, the profile, <c>NO_POSITIONS_FOR_TYPE</c> and <c>SIDE_MISMATCH</c>, the caller's Read on
/// the document, the document lookup); the tool copies no check. A refusal is an <c>isError</c> result with the closed code; nothing was dispatched and no model
/// was called. The profile is never an argument (FR-09): the closed argument set is <c>practice</c>, <c>side</c>, <c>documentId</c> and <c>idempotencyKey</c>.</para>
/// <para><b>Result.</b> The same start body as <c>spaarke_review_agreement</c>: <c>{ runId, status, consoleLink?, reviewId, routeCode, routeCodeDisplay,
/// contractType, side, replayed }</c> (ADR-015: ids and codes only). Its retry key is its own (<see cref="RetryResource"/>), so a key used for a review is not
/// a key used for a summary.</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
[McpProfileGoverned]
internal sealed class SummarizeRedlineTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_summarize_redline";

    internal const string PracticeArgument = "practice";

    internal const string SideArgument = "side";

    internal const string DocumentIdArgument = "documentId";

    internal const string IdempotencyKeyArgument = McpToolAuthorization.IdempotencyKeyArgument;

    /// <summary>The longest retry key accepted, in characters.</summary>
    internal const int IdempotencyKeyMaxLength = 200;

    internal const string RetryResource = "mcp-summarize-redline";

    internal const string LockResource = "mcp-summarize-redline-lock";

    private static readonly McpIdempotencyScope Scope = new(ToolName, RetryResource, LockResource);

    private static readonly string[] Arguments = [PracticeArgument, SideArgument, DocumentIdArgument, IdempotencyKeyArgument];

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for").</summary>
    internal const string Description =
        "Use for: summarizing the tracked changes a counterparty made in one Word (.docx) agreement the signed-in user may read, measured against "
        + "that user's own contract positions: nda, msa, svc (services), lic "
        + "(licence) or dpa (data processing). Needs the practice, the side the user acts for (for example customer or supplier for msa, "
        + "disclosing or receiving for nda) and the documentId (from spaarke_search_documents), plus an idempotencyKey "
        + "you make up once per request and send again unchanged on a retry. It returns at once with a run id and a route code; the summary runs "
        + "in the background, so call spaarke_get_agreement_review with the runId to read one line per change (its clause, the matching position "
        + "topic, a rating of meets, deviates or no_position) and the formatting-only changes listed apart. Not for: reviewing the whole agreement "
        + "against the positions (use spaarke_review_agreement); accepting, rejecting or editing the changes (it changes nothing); a Word file "
        + "with no tracked changes.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [PracticeArgument] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray("nda", "msa", "svc", "lic", "dpa"),
                ["description"] = "The practice: nda, msa, svc (services), lic (licence) or dpa.",
            },
            [SideArgument] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(
                    "mutual", "disclosing", "receiving", "customer", "supplier", "provider", "licensor", "licensee", "controller", "processor"),
                ["description"] = "The side the user acts for: nda mutual, disclosing or receiving; msa customer or supplier; svc customer or provider; "
                                  + "lic licensor or licensee; dpa controller or processor.",
            },
            [DocumentIdArgument] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The id (GUID) of the Word (.docx) document with the counterparty's tracked changes, from spaarke_list_documents or spaarke_search_documents.",
            },
            [IdempotencyKeyArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = IdempotencyKeyMaxLength,
                ["description"] = "A value you make up once for this request (for example a GUID) and send again unchanged on a retry.",
            },
        },
        ["required"] = new JsonArray(PracticeArgument, SideArgument, DocumentIdArgument, IdempotencyKeyArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            SummarizeAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Summarize a counterparty's tracked changes against my positions",
                Description = Description,
                ReadOnly = false,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = 1 when a summary was started).</summary>
    internal static Task<CallToolResult> SummarizeAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        ITenantCache cache,
        IContractReviewAi reviews,
        TimeProvider time,
        ILogger<SummarizeRedlineTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, cache, reviews, logger, cancellationToken),
            result => result.IsError == true ? 0 : 1);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        ITenantCache cache,
        IContractReviewAi reviews,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no summary. Checked first, with the test every tool applies; the service checks it again.
        if (!PlanAndLookupToolSupport.HasCaller(http) || string.IsNullOrEmpty(CallerResolution.ResolveObjectId(http!.User)))
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!TryReadArguments(arguments, http, out var input, out var argumentError))
        {
            return argumentError!;
        }

        return await McpIdempotency.RunOnceAsync<RetryEntry>(
            Scope, cache, http, input.IdempotencyKey, FingerprintOf(input),
            replay: earlier => ResultOf(earlier, replayed: true),
            run: async () =>
            {
                ContractReviewStartResult started;
                try
                {
                    started = await reviews.StartRedlineAsCallerAsync(http, input.Practice, input.Side, input.DocumentId, cancellationToken);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // ADR-015: the exception type only. A fault is "could not start", never a refusal of the caller.
                    logger.LogWarning("MCP tool {ToolName}: the start faulted ({ExceptionType}).", ToolName, ex.GetType().Name);
                    return (DocumentToolSupport.Failure(StartFailed, http), null);
                }

                if (started is not { Outcome: ContractReviewStartOutcome.Started, RunId: { } runId, ReviewId: { } reviewId, RouteCode: { } routeCode, RouteCodeDisplay: { } display })
                {
                    return (DocumentToolSupport.Failure(ErrorOf(started), http), null);
                }

                var entry = new RetryEntry(
                    runId, reviewId, routeCode, display, started.ContractType ?? string.Empty, started.Side ?? input.Side, started.ConsoleLink, FingerprintOf(input));
                return (ResultOf(entry, replayed: false), entry);
            },
            logger, cancellationToken);
    }

    /// <summary>A start that faulted: this host's own code.</summary>
    internal static McpToolError StartFailed { get; } = new(
        "contract.redline-start-failed", "The redline summary could not be started right now. Try again shortly.", StatusCodes.Status503ServiceUnavailable);

    /// <summary>
    /// The tool's answer for a start that did not run: the service's closed code, fixed text and a status. Pure; never the exception, the document
    /// or a position (ADR-015). An unknown code is the generic unavailable answer, never passed through.
    /// </summary>
    internal static McpToolError ErrorOf(ContractReviewStartResult started) =>
        started.Code switch
        {
            AgentProfileResolutionCodes.CallerUnresolved => new McpToolError(
                AgentProfileResolutionCodes.CallerUnresolved,
                "Spaarke could not match the signed-in user to a Spaarke user, so no contract positions apply. Contact your administrator.",
                StatusCodes.Status403Forbidden),
            AgentProfileResolutionCodes.CallerExternal => new McpToolError(
                AgentProfileResolutionCodes.CallerExternal,
                "Contract agent functions are available to internal users only, so no summary was started.",
                StatusCodes.Status403Forbidden),
            AgentProfileResolutionCodes.NoProfile => new McpToolError(
                AgentProfileResolutionCodes.NoProfile,
                "No contract agent profile is set up for the signed-in user, so no summary was started. Ask an administrator to set one up.",
                StatusCodes.Status403Forbidden),
            AgentProfileResolutionCodes.ProfileInvalid => new McpToolError(
                AgentProfileResolutionCodes.ProfileInvalid,
                "The signed-in user's contract agent profile is not valid, so no summary was started. Ask an administrator to fix it.",
                StatusCodes.Status409Conflict),
            AgentProfileResolutionCodes.ProfileUnavailable => new McpToolError(
                AgentProfileResolutionCodes.ProfileUnavailable,
                "Spaarke could not read the signed-in user's contract agent profile right now. Try again shortly.",
                StatusCodes.Status503ServiceUnavailable),
            ContractReviewCodes.SideMismatch => new McpToolError(
                ContractReviewCodes.SideMismatch,
                "The signed-in user's contract positions for this practice are not written for that side. Nothing was summarized. Ask for the side "
                + "they are written for, or ask an administrator to add positions for this side.",
                StatusCodes.Status422UnprocessableEntity),
            ContractReviewCodes.NoPositionsForType => new McpToolError(
                ContractReviewCodes.NoPositionsForType,
                "The signed-in user's contract agent profile has no positions for this practice, on any side. Nothing was summarized. Ask an "
                + "administrator to add positions for this practice.",
                StatusCodes.Status422UnprocessableEntity),
            ContractReviewCodes.PracticeUnknown => new McpToolError(
                ContractReviewCodes.PracticeUnknown, "The practice must be one of nda, msa, svc, lic or dpa.", StatusCodes.Status400BadRequest),
            ContractReviewCodes.InvalidInput => new McpToolError(
                ContractReviewCodes.InvalidInput, "The side or the document id is not valid. Check the arguments and send the call again.", StatusCodes.Status400BadRequest),
            ContractReviewCodes.DocumentNotReadable => new McpToolError(
                ContractReviewCodes.DocumentNotReadable,
                "The document does not exist, or the signed-in user may not read it. Nothing was summarized.",
                StatusCodes.Status404NotFound),
            ContractReviewCodes.DocumentUnsupported => new McpToolError(
                ContractReviewCodes.DocumentUnsupported,
                "The document has no Word (.docx) file with tracked changes to summarize. Only a Word agreement can be summarized.",
                StatusCodes.Status400BadRequest),
            ContractReviewCodes.DocumentLookupFailed => new McpToolError(
                ContractReviewCodes.DocumentLookupFailed,
                "Spaarke could not look up the document's file right now, so nothing was summarized. Try again shortly.",
                StatusCodes.Status503ServiceUnavailable),
            ContractReviewCodes.AccessCheckFailed => new McpToolError(
                ContractReviewCodes.AccessCheckFailed,
                "Spaarke could not check the signed-in user's access to the document right now, so nothing was summarized. Try again shortly.",
                StatusCodes.Status503ServiceUnavailable),
            ContractReviewCodes.Disabled => new McpToolError(
                ContractReviewCodes.Disabled, "Redline summary is not switched on in this environment.", StatusCodes.Status503ServiceUnavailable),
            ContractReviewCodes.RunRecordUnavailable or ContractReviewCodes.DispatchFailed => new McpToolError(
                started.Code, "The redline summary could not be started right now. Nothing was summarized. Try again shortly.", StatusCodes.Status503ServiceUnavailable),
            _ => StartFailed,
        };

    /// <summary>
    /// The start result: the shared <see cref="McpLongRunning.Started"/> shape (<c>runId</c>, <c>status</c>, <c>consoleLink</c>) with the review id, route
    /// code, type and side added, or, where this host builds no console link, the same members without it. Pure.
    /// </summary>
    internal static CallToolResult ResultOf(RetryEntry entry, bool replayed)
    {
        var runId = entry.RunId.ToString("D");
        var line = replayed
            ? $"Redline summary already started with this key: {entry.ReviewId} {entry.RouteCodeDisplay}. Call {GetAgreementReviewTool.ToolName} with this runId to read it."
            : $"Started the redline summary {entry.ReviewId} {entry.RouteCodeDisplay} ({entry.ContractType}, {entry.Side}). It runs in the background; "
              + $"call {GetAgreementReviewTool.ToolName} with this runId to read a line for each change.";
        line = McpText.SingleLine(line);

        var started = entry.ConsoleLink is { } link
            ? McpLongRunning.Started(runId, McpRunState.Running, link, line)
            : DecisionToolCall.Success(line, new LinklessStartBody(runId, "running"));

        // The shared start body, extended: the run's identity is what the user is given back (FR-06, FR-13).
        var body = started.StructuredContent is { ValueKind: JsonValueKind.Object } existing
            ? JsonNode.Parse(existing.GetRawText())!.AsObject()
            : new JsonObject { ["runId"] = runId, ["status"] = "running" };
        body["reviewId"] = entry.ReviewId;
        body["routeCode"] = entry.RouteCode;
        body["routeCodeDisplay"] = entry.RouteCodeDisplay;
        body["contractType"] = entry.ContractType;
        body["side"] = entry.Side;
        body["replayed"] = replayed;
        started.StructuredContent = JsonSerializer.SerializeToElement(body);
        return started;
    }

    /// <summary>The start body where no console link could be built (the members <see cref="McpLongRunning.Started"/> has, less the link).</summary>
    private sealed record LinklessStartBody(string RunId, string Status);

    /// <summary>What the retry key keeps: the summary it started and the fingerprint of the inputs that started it (no key, no document text).</summary>
    internal sealed record RetryEntry(
        Guid RunId, string ReviewId, string RouteCode, string RouteCodeDisplay, string ContractType, string Side, string? ConsoleLink, string Fingerprint)
        : IMcpRetryEntry;

    internal readonly record struct RedlineInput(string Practice, string Side, Guid DocumentId, string IdempotencyKey);

    /// <summary>
    /// The closed argument set: <c>practice</c>, <c>side</c>, <c>documentId</c> and <c>idempotencyKey</c>, all required non-empty strings. Any other
    /// argument (an agent id, a profile id, a firm id) is refused with the fix, never ignored.
    /// </summary>
    internal static bool TryReadArguments(
        IDictionary<string, JsonElement>? arguments, HttpContext? http, out RedlineInput input, out CallToolResult? error)
    {
        input = default;
        if (!DocumentToolSupport.TryReadStringArguments(arguments, ToolName, Arguments, http, out var values, out error))
        {
            return false;
        }

        var (practice, side, documentText, key) = (values[0], values[1], values[2], values[3]);
        if (!Guid.TryParse(documentText, out var documentId) || documentId == Guid.Empty)
        {
            error = DocumentToolSupport.Failure(new McpToolError(
                DocumentToolSupport.InvalidIdReasonCode, $"'{DocumentIdArgument}' must be the document's id (a GUID).", StatusCodes.Status400BadRequest), http);
            return false;
        }

        if (key.Length > IdempotencyKeyMaxLength)
        {
            error = DocumentToolSupport.InvalidArgument($"'{IdempotencyKeyArgument}' must be at most {IdempotencyKeyMaxLength} characters.", http);
            return false;
        }

        input = new RedlineInput(practice, side, documentId, key);
        return true;
    }

    /// <summary>The inputs a retry must repeat: the practice, the side and the document (this tool has its own retry store, so a review's key never matches).</summary>
    internal static string FingerprintOf(RedlineInput input) =>
        McpIdempotency.FingerprintOf(input.Practice, input.Side, input.DocumentId.ToString("D"));
}
