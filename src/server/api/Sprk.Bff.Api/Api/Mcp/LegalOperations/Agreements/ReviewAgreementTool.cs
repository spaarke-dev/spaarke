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
// specialist-legal-agents-contracts-r2 task 020 (spec FR-02, FR-03, FR-06, FR-09, FR-13, FR-15, FR-16, NFR-01; ADR-013, ADR-015, ADR-039, ADR-043).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md). A thin MCP adapter inside the BFF over IContractReviewAi
// (PublicContracts) on the /mcp/legal-operations host: no package, no DI registration (found by [McpArea]), no background work of its own
// (the one engine dispatch and its completion are the contract engine's, ADR-052), no Services/Ai type outside PublicContracts (ADR-013).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: IContractReviewAi (this task's seam, over AgentProfileResolver, ReviewIdentityService and ContractEngineDispatchService);
//     McpIdempotency (the retry key every model-callable write uses); McpLongRunning (the shared start-then-status result);
//     [McpProfileGoverned] (task 011: the tool is listed and callable only for a caller whose profile names it).
//   Extension: nothing to extend: the tool adds only the argument check, the retry entry's shape and the slim result.
//   Cost of doing nothing: a contracts agent has no way to start a review (FR-02 fails).
// =====================================================================================================================

/// <summary>
/// <c>spaarke_review_agreement</c> (FR-02): starts a review of one agreement against the signed-in caller's OWN compiled positions for the
/// practice (<c>nda</c>, <c>msa</c>, <c>svc</c>, <c>lic</c>, <c>dpa</c>) and the side the caller acts for, and returns the review id and route code
/// at once. The review runs in the background; <c>spaarke_get_agreement_review</c> reports it. Profile-governed (FR-16) and a model-callable
/// reversible write (NFR-06: it starts a run and writes nothing to the document; idempotent with a required <c>idempotencyKey</c>).
/// </summary>
/// <remarks>
/// <para><b>Nothing is decided here.</b> The caller's profile, the side check (<c>SIDE_MISMATCH</c>), the caller's Read on the document, the review
/// identity and the one engine dispatch are <see cref="IContractReviewAi.StartAsCallerAsync"/>'s, in that order, with exactly
/// <c>IHttpContextAccessor.HttpContext</c>. The tool copies no check. A refusal is an <c>isError</c> result with the closed code; nothing was
/// dispatched and no model was called.</para>
/// <para><b>The profile is never an argument.</b> No agent id, profile id or firm id is read from the call: the profile is the signed-in caller's own
/// (FR-09). The tool takes the practice, the side, the document and the retry key, and refuses any other argument.</para>
/// <para><b>Retry key.</b> <see cref="McpIdempotency"/> owns it: per caller and key, the first started review is kept for 24 hours with a fingerprint
/// of the inputs; the same key with the same inputs returns that review again without a second run. A cache fault fails open (the default), as for
/// <c>spaarke_run_playbook</c>: a duplicate review costs one more run, not a harm.</para>
/// <para><b>Result.</b> <c>structuredContent</c> is <c>{ runId, status, consoleLink?, reviewId, routeCode, routeCodeDisplay, contractType, side, replayed }</c>
/// (ADR-015: ids and codes only, no document or position text). The reply to the user carries <c>routeCodeDisplay</c> (FR-13).</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
[McpProfileGoverned]
internal sealed class ReviewAgreementTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_review_agreement";

    internal const string PracticeArgument = "practice";

    internal const string SideArgument = "side";

    internal const string DocumentIdArgument = "documentId";

    internal const string IdempotencyKeyArgument = McpToolAuthorization.IdempotencyKeyArgument;

    /// <summary>The longest retry key accepted, in characters.</summary>
    internal const int IdempotencyKeyMaxLength = 200;

    internal const string RetryResource = "mcp-review-agreement";

    internal const string LockResource = "mcp-review-agreement-lock";

    private static readonly McpIdempotencyScope Scope = new(ToolName, RetryResource, LockResource);

    private static readonly string[] Arguments = [PracticeArgument, SideArgument, DocumentIdArgument, IdempotencyKeyArgument];

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for").</summary>
    internal const string Description =
        "Use for: reviewing one Word (.docx) agreement the signed-in user may read against that user's own contract positions (their firm's "
        + "and their own, already combined): nda, msa (master services), svc (services), lic (licence) or dpa (data processing). Needs the "
        + "practice, the side the user acts for (for example customer or supplier for msa, disclosing or receiving for nda) and the documentId "
        + "(from spaarke_list_documents or spaarke_search_documents), plus an idempotencyKey you make up once per review and send again "
        + "unchanged on a retry. It returns at once with a review id and a route code; the review runs in the background, so call "
        + "spaarke_get_agreement_review with the runId to read the outcome of every position. Not for: redlining or editing the document "
        + "(it changes nothing); a side the user's positions are not written for (it refuses with SIDE_MISMATCH); reading a review "
        + "(use spaarke_get_agreement_review).";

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
                ["description"] = "The id (GUID) of the Word (.docx) document to review, from spaarke_list_documents or spaarke_search_documents.",
            },
            [IdempotencyKeyArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = IdempotencyKeyMaxLength,
                ["description"] = "A value you make up once for this review (for example a GUID) and send again unchanged on a retry.",
            },
        },
        ["required"] = new JsonArray(PracticeArgument, SideArgument, DocumentIdArgument, IdempotencyKeyArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            ReviewAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Review an agreement against my positions",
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

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = 1 when a review was started).</summary>
    internal static Task<CallToolResult> ReviewAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        ITenantCache cache,
        IContractReviewAi reviews,
        TimeProvider time,
        ILogger<ReviewAgreementTool> logger,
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
        // ADR-028 A10: no caller, no review. Checked first, with the test every tool applies; the service checks it again.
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
                    started = await reviews.StartAsCallerAsync(http, input.Practice, input.Side, input.DocumentId, cancellationToken);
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
        "contract.review-start-failed", "The agreement review could not be started right now. Try again shortly.", StatusCodes.Status503ServiceUnavailable);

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
                "Contract agent functions are available to internal users only, so no review was started.",
                StatusCodes.Status403Forbidden),
            AgentProfileResolutionCodes.NoProfile => new McpToolError(
                AgentProfileResolutionCodes.NoProfile,
                "No contract agent profile is set up for the signed-in user, so no review was started. Ask an administrator to set one up.",
                StatusCodes.Status403Forbidden),
            AgentProfileResolutionCodes.ProfileInvalid => new McpToolError(
                AgentProfileResolutionCodes.ProfileInvalid,
                "The signed-in user's contract agent profile is not valid, so no review was started. Ask an administrator to fix it.",
                StatusCodes.Status409Conflict),
            AgentProfileResolutionCodes.ProfileUnavailable => new McpToolError(
                AgentProfileResolutionCodes.ProfileUnavailable,
                "Spaarke could not read the signed-in user's contract agent profile right now. Try again shortly.",
                StatusCodes.Status503ServiceUnavailable),
            ContractReviewCodes.SideMismatch => new McpToolError(
                ContractReviewCodes.SideMismatch,
                "The signed-in user's contract positions for this practice are not written for that side. Nothing was reviewed. Ask for the side "
                + "they are written for, or ask an administrator to add positions for this side.",
                StatusCodes.Status422UnprocessableEntity),
            ContractReviewCodes.NoPositionsForType => new McpToolError(
                ContractReviewCodes.NoPositionsForType,
                "The signed-in user's contract agent profile has no positions for this practice, on any side. Nothing was reviewed. Ask an "
                + "administrator to add positions for this practice.",
                StatusCodes.Status422UnprocessableEntity),
            ContractReviewCodes.PracticeUnknown => new McpToolError(
                ContractReviewCodes.PracticeUnknown, "The practice must be one of nda, msa, svc, lic or dpa.", StatusCodes.Status400BadRequest),
            ContractReviewCodes.InvalidInput => new McpToolError(
                ContractReviewCodes.InvalidInput, "The side or the document id is not valid. Check the arguments and send the call again.", StatusCodes.Status400BadRequest),
            ContractReviewCodes.DocumentNotReadable => new McpToolError(
                ContractReviewCodes.DocumentNotReadable,
                "The document does not exist, or the signed-in user may not read it. Nothing was reviewed.",
                StatusCodes.Status404NotFound),
            ContractReviewCodes.DocumentUnsupported => new McpToolError(
                ContractReviewCodes.DocumentUnsupported,
                "The document has no Word (.docx) file to review. Only a Word agreement can be reviewed.",
                StatusCodes.Status400BadRequest),
            ContractReviewCodes.DocumentLookupFailed => new McpToolError(
                ContractReviewCodes.DocumentLookupFailed,
                "Spaarke could not look up the document's file right now, so nothing was reviewed. Try again shortly.",
                StatusCodes.Status503ServiceUnavailable),
            ContractReviewCodes.AccessCheckFailed => new McpToolError(
                ContractReviewCodes.AccessCheckFailed,
                "Spaarke could not check the signed-in user's access to the document right now, so nothing was reviewed. Try again shortly.",
                StatusCodes.Status503ServiceUnavailable),
            ContractReviewCodes.Disabled => new McpToolError(
                ContractReviewCodes.Disabled, "Agreement review is not switched on in this environment.", StatusCodes.Status503ServiceUnavailable),
            ContractReviewCodes.RunRecordUnavailable or ContractReviewCodes.DispatchFailed => new McpToolError(
                started.Code, "The agreement review could not be started right now. Nothing was reviewed. Try again shortly.", StatusCodes.Status503ServiceUnavailable),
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
            ? $"Agreement review already started with this key: {entry.ReviewId} {entry.RouteCodeDisplay}. Call {GetAgreementReviewTool.ToolName} with this runId to read it."
            : $"Started the agreement review {entry.ReviewId} {entry.RouteCodeDisplay} ({entry.ContractType}, {entry.Side}). It runs in the background; "
              + $"call {GetAgreementReviewTool.ToolName} with this runId to read the outcome of each position.";
        line = McpText.SingleLine(line);

        var started = entry.ConsoleLink is { } link
            ? McpLongRunning.Started(runId, McpRunState.Running, link, line)
            : DecisionToolCall.Success(line, new LinklessStartBody(runId, "running"));

        // The shared start body, extended: the review's identity is what the user is given back (FR-06, FR-13).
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

    /// <summary>What the retry key keeps: the review it started and the fingerprint of the inputs that started it (no key, no document text).</summary>
    internal sealed record RetryEntry(
        Guid RunId, string ReviewId, string RouteCode, string RouteCodeDisplay, string ContractType, string Side, string? ConsoleLink, string Fingerprint)
        : IMcpRetryEntry;

    internal readonly record struct ReviewInput(string Practice, string Side, Guid DocumentId, string IdempotencyKey);

    /// <summary>
    /// The closed argument set: <c>practice</c>, <c>side</c>, <c>documentId</c> and <c>idempotencyKey</c>, all required non-empty strings. Any other
    /// argument (an agent id, a profile id, a firm id) is refused with the fix, never ignored.
    /// </summary>
    internal static bool TryReadArguments(
        IDictionary<string, JsonElement>? arguments, HttpContext? http, out ReviewInput input, out CallToolResult? error)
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

        input = new ReviewInput(practice, side, documentId, key);
        return true;
    }

    /// <summary>The inputs a retry must repeat: the practice, the side and the document.</summary>
    internal static string FingerprintOf(ReviewInput input) =>
        McpIdempotency.FingerprintOf(input.Practice, input.Side, input.DocumentId.ToString("D"));
}
