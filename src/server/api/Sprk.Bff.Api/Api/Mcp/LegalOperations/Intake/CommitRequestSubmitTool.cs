using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Search;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;

// =====================================================================================================================
// spaarke-intake-pipeline-r1 task 044, submit half (spec FR-21 a; NFR-02).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md). A thin, app-only MCP adapter inside the BFF over
// IntakeDocumentSubmit, on the /mcp/legal-operations host: no package, no DI registration (found by [McpArea]), no background work, no
// AI-internal type.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: IntakeDocumentSubmit.SubmitAsync (every question and the write), POST /api/intake/requests (the Console door: a file of a chat
//     session, not a stored document), McpIdempotency (one write per key), spaarke_save_record_changes (the app-only write behind a card).
//   Extension: this IS the extension: the submit is the service's; the tool adds the retry key and the words of each outcome. Separate from
//     spaarke_submit_request because a model-visible tool must not write.
//   Cost of doing nothing: the Submit button of the card has nothing to call (FR-21).
// =====================================================================================================================

/// <summary>
/// <c>spaarke_commit_request_submit</c> (FR-21): what the submit card calls when the person presses Submit. App-only
/// (<c>_meta.ui.visibility</c> exactly <c>["app"]</c>; <see cref="McpToolAuthorization.AppOnlyTools"/>).
/// </summary>
/// <remarks>
/// <para><b>Everything is asked again when the person presses Submit.</b> <see cref="IntakeDocumentSubmit.SubmitAsync"/> asks every question as
/// the signed-in person, with their own token. The call needs no earlier <c>spaarke_submit_request</c> and gets no other answer without
/// one.</para>
/// <para><b>Once per card and document.</b> The retry key is the card key with the document (<see cref="IntakeDocumentSubmit.KeyOf"/>), per
/// caller: a repeat answers the same request, another type, or a card whose earlier attempt can no longer go on, is <see cref="KeyReused"/>, another document is its own request. Only a submitted
/// request is kept; after any other outcome the next press asks everything again. The key fails open: the service itself makes one request per
/// key.</para>
/// <para><b>Not cut off by the caller.</b> The submit runs on <see cref="SubmitDeadline"/>, as <c>spaarke_commit_record_create</c>'s, because
/// the host stops waiting before a large file is copied. The next press then answers the same request.</para>
/// <para><b>Errors (ADR-019).</b> One fixed code, message and status per outcome (<see cref="ErrorOf"/>), with no name of a file, a record or
/// a person. Logs: ids, outcome and exception type (ADR-015).</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class CommitRequestSubmitTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_commit_request_submit";

    internal const string CardKeyArgument = McpToolAuthorization.IdempotencyKeyArgument;

    internal const string DocumentRefusedCode = "INTAKE_DOCUMENT_REFUSED";
    internal const string FileRefusedCode = "INTAKE_FILE_REFUSED";
    internal const string FileTooLargeCode = "INTAKE_FILE_TOO_LARGE";

    /// <summary>The submit's own deadline: only a degraded dependency reaches it.</summary>
    internal static readonly TimeSpan SubmitDeadline = TimeSpan.FromMinutes(4);

    /// <summary>How long a press holds its key: the deadline and the number read after it.</summary>
    internal static readonly TimeSpan SubmitLockDuration = SubmitDeadline + TimeSpan.FromMinutes(2);

    private static readonly McpIdempotencyScope Scope = new(ToolName, "mcp-commit-request-submit", "mcp-commit-request-submit-lock");

    internal static McpToolError Unavailable { get; } = new(
        IntakeSubmitEndpoints.UnavailableCode, "The request could not be submitted right now. Try again.", StatusCodes.Status503ServiceUnavailable);

    internal static McpToolError KeyReused { get; } = new(
        IntakeSubmitEndpoints.KeyReusedCode, "This card can no longer be used, and nothing more was sent. Ask Copilot to open the submit card again.", StatusCodes.Status409Conflict);

    /// <summary>Another press of the same card has not finished: the host's own code, in the card's words.</summary>
    internal static McpToolError InProgress { get; } = McpIdempotency.KeyInProgress with
    {
        Message = "This document is still being submitted. Wait a moment, then press Submit again. It is not sent twice.",
    };

    internal const string Description =
        "Use for: the Spaarke submit card only. It submits one stored document as an intake request when the user presses Submit. Not for: the "
        + "model; opening the card (use spaarke_submit_request); the status of a request (use spaarke_get_request_status).";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [SubmitRequestTool.DocumentIdArgument] = SubmitRequestTool.DocumentIdSchema(),
            [SubmitRequestTool.RequestTypeArgument] = SubmitRequestTool.RequestTypeSchema(),
            [CardKeyArgument] = new JsonObject { ["type"] = "string", ["description"] = "The card's key (GUID): the same key submits the document once." },
        },
        ["required"] = new JsonArray(SubmitRequestTool.DocumentIdArgument, CardKeyArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            SubmitAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Submit the document of a card",
                Description = Description,
                ReadOnly = false,
                Destructive = false,
                Idempotent = true,
                OpenWorld = false,
                // MCP Apps visibility: listed to the submit card (app), never to the model.
                Meta = PlanAndLookupToolSupport.AppOnlyMeta(),
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (rows = 1 when submitted).</summary>
    internal static Task<CallToolResult> SubmitAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        ITenantCache cache,
        IntakeDocumentSubmit submit,
        IntakeRequestSubmitService requests,
        IOptions<DataverseOptions> dataverse,
        TimeProvider time,
        ILogger<CommitRequestSubmitTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(
                request.Params?.Arguments, accessor.HttpContext, cache, submit, requests, dataverse.Value.EnvironmentUrl, time, logger, cancellationToken),
            result => result.IsError == true ? 0 : 1);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        ITenantCache cache,
        IntakeDocumentSubmit submit,
        IntakeRequestSubmitService requests,
        string? environmentUrl,
        TimeProvider time,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, nothing asked and nothing written.
        if (!SubmitRequestTool.TryGetPerson(http, out var person, out var token))
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!SubmitRequestTool.TryReadArguments(arguments, ToolName, CardKeyArgument, http!, out var input, out var argumentError))
        {
            return argumentError!;
        }

        var baseUrl = DecisionsTextSummary.ConsoleBaseUrl(environmentUrl);
        var fingerprint = McpIdempotency.FingerprintOf(input.RequestType ?? string.Empty);
        var result = await McpIdempotency.RunOnceAsync<RetryEntry>(
            Scope, cache, http!, IntakeDocumentSubmit.KeyOf(input.CardKey, input.DocumentId), fingerprint,
            replay: earlier => ResultOf(earlier.RequestId, earlier.RequestNumber, baseUrl),
            run: SubmitOnceAsync,
            logger, cancellationToken, lockDuration: SubmitLockDuration);

        // The key's own refusals in the card's words.
        return DecisionToolCall.OutcomeOf(result) switch
        {
            McpIdempotency.KeyReusedReasonCode => DocumentToolSupport.Failure(KeyReused, http),
            McpIdempotency.KeyInProgressReasonCode => DocumentToolSupport.Failure(InProgress, http),
            _ => result,
        };

        async Task<(CallToolResult Result, RetryEntry? Kept)> SubmitOnceAsync()
        {
            using var deadline = new CancellationTokenSource(SubmitDeadline, time);
            IntakeDocumentSubmitResult submitted;
            try
            {
                submitted = await submit.SubmitAsync(
                    http!, person, token, input.DocumentId, input.RequestType is null ? null : FrontDoorIntake.NdaRequestType, input.CardKey, deadline.Token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                logger.LogWarning("MCP tool {ToolName}: the submit passed its deadline. DocumentId={DocumentId}", ToolName, input.DocumentId);
                return (DocumentToolSupport.Failure(Unavailable, http), null);
            }

            if (submitted is not { Outcome: IntakeDocumentSubmitOutcome.Submitted, RequestId: { } requestId })
            {
                // Nothing is kept: the next press asks everything again.
                return (DocumentToolSupport.Failure(ErrorOf(submitted.Outcome), http), null);
            }

            // As the Console reads it. Null when it cannot be read: the request stands.
            var number = await requests.ReadRequestNumberAsync(requestId, CancellationToken.None);
            return (ResultOf(requestId, number, baseUrl), new RetryEntry(fingerprint, requestId, number));
        }
    }

    /// <summary>The one error of each outcome that is not a submitted request. An outcome it does not know is <see cref="Unavailable"/>.</summary>
    internal static McpToolError ErrorOf(IntakeDocumentSubmitOutcome outcome) => outcome switch
    {
        IntakeDocumentSubmitOutcome.Disabled => SubmitRequestTool.Disabled,
        IntakeDocumentSubmitOutcome.Forbidden => new(IntakeSubmitEndpoints.ForbiddenCode, "You cannot submit requests.", StatusCodes.Status403Forbidden),
        IntakeDocumentSubmitOutcome.RequestTypeUnsupported => new(
            IntakeSubmitEndpoints.RequestTypeUnsupportedCode, "This request type cannot be submitted from here.", StatusCodes.Status400BadRequest),
        IntakeDocumentSubmitOutcome.NotFound => SubmitRequestTool.NotFound,
        IntakeDocumentSubmitOutcome.DocumentRefused => new(
            DocumentRefusedCode, "This document cannot be submitted from here.", StatusCodes.Status409Conflict),
        IntakeDocumentSubmitOutcome.NotReviewable => new(
            IntakeSubmitEndpoints.NotReviewableCode,
            "Only Word (.docx) files can be sent for NDA review. Choose \"Let Spaarke decide\" and press Submit again.",
            StatusCodes.Status400BadRequest),
        IntakeDocumentSubmitOutcome.FileRefused => new(
            FileRefusedCode, "The file of this document cannot be used, so nothing was submitted.", StatusCodes.Status422UnprocessableEntity),
        IntakeDocumentSubmitOutcome.FileTooLarge => new(
            FileTooLargeCode,
            $"The file is larger than {IntakeDocumentSubmit.MaxFileBytes / (1024 * 1024)} MB, so it cannot be submitted.",
            StatusCodes.Status413PayloadTooLarge),
        IntakeDocumentSubmitOutcome.KeyReused => KeyReused,
        IntakeDocumentSubmitOutcome.ContainerRefused => new(
            IntakeSubmitEndpoints.ContainerRefusedCode,
            "This document cannot be submitted as a request: no storage is available for it. Contact your administrator.",
            StatusCodes.Status422UnprocessableEntity),
        IntakeDocumentSubmitOutcome.OwnerUnresolved => new(
            IntakeSubmitEndpoints.OwnerUnresolvedCode,
            "The owning team could not be determined. Nothing was submitted; contact your administrator.",
            StatusCodes.Status500InternalServerError),
        _ => Unavailable,
    };

    /// <summary>The success result: the request's id, its number when it could be read, and its Spaarke link. Pure.</summary>
    internal static CallToolResult ResultOf(Guid requestId, string? requestNumber, string? consoleBaseUrl)
    {
        var id = requestId.ToString("D");
        var number = string.IsNullOrWhiteSpace(requestNumber) ? null : requestNumber;
        return DecisionToolCall.Success(
            $"The document was submitted as request {(number is null ? id : McpText.SingleLine(number))}.",
            new SubmitBody(id, number, SearchToolSupport.OpenLink(consoleBaseUrl, IntakeRunStore.RequestEntity, id)));
    }

    /// <summary><c>structuredContent</c> of <c>spaarke_commit_request_submit</c>, read by the card.</summary>
    internal sealed record SubmitBody(string RequestId, string? RequestNumber, string? Link);

    /// <summary>What the key keeps of a submitted request: ids only.</summary>
    internal sealed record RetryEntry(string Fingerprint, Guid RequestId, string? RequestNumber) : IMcpRetryEntry;
}
