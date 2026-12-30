using Sprk.Bff.Api.Infrastructure.Authentication;
using System.Runtime.ExceptionServices;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Sessions;

namespace Sprk.Bff.Api.Api.Ai;

/// <summary>
/// Direct BFF endpoint for the catalog-driven chat-summarize capability (FR-P1-01).
/// <c>POST /api/ai/chat/sessions/{sessionId}/summarize</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Catalog path (FR-P1-01 task 020 → FR-P3-05 task 044 convergence)</b>: this endpoint
/// resolves the <c>chat-summarize</c> Binding row (<c>sprk_playbookconsumer</c>) via
/// <see cref="Services.Ai.PublicContracts.IConsumerRoutingService.ResolveBindingAsync"/>
/// and delegates execution to <see cref="SessionDispatchOrchestrator.DispatchAsync"/> —
/// the ONE dispatch seam every capability execution flows through (loop capability tools,
/// chip clicks, gate-resolve, and this direct endpoint). The dispatch seam loads the
/// SUM-CHAT@v1 <c>sprk_analysisaction</c> row (<c>kind: prompted</c>), executes it via the
/// prompted executor (ActionRunner + PromptSchemaRenderer), and writes the ledger entry
/// BEFORE the terminal render chunk (ADR-040). No summarize-specific orchestration lives
/// anywhere anymore (ADR-039: the Binding table is the only routing surface) — the former
/// summarize-named orchestrator shell was deleted per NFR-08 (hard cutover; the FR-04
/// multi-file interjection chunk was retired with it so all entry paths share ONE
/// execution UX; the dispatch seam appends the Binding's transition chips after the
/// terminal chunk, same as a chip click).
/// </para>
/// <para>
/// <b>Placement Justification (per <c>.claude/constraints/bff-extensions.md</c> + CLAUDE.md §10)</b>:
/// this endpoint belongs in BFF — not in CRUD code, not in a shared library, not as a
/// direct PCF/Code-Page call. Reasons:
/// <list type="number">
///   <item><b>SSE streaming requires a long-lived HTTP connection</b> — only the BFF
///         server-side surface can hold the connection open while
///         <see cref="SessionDispatchOrchestrator"/> emits
///         <see cref="AnalysisChunk"/> events.</item>
///   <item><b>Server-side AI execution</b> — the dispatch seam composes the session-file
///         text source + <see cref="IOpenAiClient"/> Structured Outputs + the SUM-CHAT@v1
///         JPS prompt loaded from <c>sprk_analysisaction</c>. None of these can be
///         safely composed in a client.</item>
///   <item><b>OBO auth</b> — the dispatch seam's downstream Graph + AI Search calls run on
///         a fresh bearer token resolved from the request principal per Auth v2 (ADR-028).
///         Frontend code cannot resolve OBO tokens.</item>
///   <item><b>Rate limiting + correlation ID</b> — the <c>ai-context</c> policy (ADR-016)
///         and per-request <c>X-Correlation-Id</c> propagation only function at the BFF
///         boundary.</item>
/// </list>
/// </para>
/// <para>
/// <b>Auth + rate-limit (ADR-008 + ADR-016)</b>: <c>RequireAuthorization()</c> at the route
/// group (token validation) + <c>AddAiAuthorizationFilter()</c> resource-level endpoint
/// filter (read-access check) + <c>RequireRateLimiting("ai-context")</c> shared AI policy.
/// The <c>ai-context</c> policy is verified to exist in <c>RateLimitingModule.cs</c>
/// (sliding-window 60 req/min/user). No new rate-limit policy is defined.
/// </para>
/// <para>
/// <b>ProblemDetails (ADR-019)</b>: every error path returns ProblemDetails with a stable
/// <c>errorCode</c> string extension AND a <c>correlationId</c> extension set to
/// <see cref="HttpContext.TraceIdentifier"/>. Detail strings NEVER leak document content,
/// prompts, or model output (orchestrator exception messages are mapped to stable
/// error-codes; raw exception text is logged but not returned).
/// </para>
/// <para>
/// <b>Fresh OBO token per request (ADR-028)</b>: the handler never snapshots the bearer
/// token into a closure. The dispatch seam + its downstream dependencies (session-file
/// text source, <see cref="IOpenAiClient"/>) resolve their tokens via DI inside the
/// per-request scope — verified by reading the <c>SessionDispatchOrchestrator</c>
/// constructor (no string token parameter).
/// </para>
/// <para>
/// <b>Asymmetric-registration (R5 CLAUDE.md §10 F.1)</b>: this endpoint maps
/// UNCONDITIONALLY (no <c>if (flag)</c> guard). <see cref="SessionDispatchOrchestrator"/>
/// is registered UNCONDITIONALLY within <c>AnalysisServicesModule</c> (compound-ON) with
/// a Null-Object mirror in <c>AddNullObjectsForCompoundOff</c>.
/// Asymmetric-registration rule satisfied.
/// </para>
/// </remarks>
public static class SummarizeSessionEndpoint
{
    /// <summary>
    /// JSON serialization options for SSE event payloads (camelCase; matches sibling Chat
    /// endpoints). Internal (not private) so <see cref="DispatchSessionEndpoint"/> reuses
    /// the SAME serializer — ONE AnalysisChunk wire shape across the summarize + dispatch
    /// streams (task 023b integration seam).
    /// </summary>
    internal static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    // ─── Stable errorCode extensions (ADR-019) ──────────────────────────────────────
    // These strings are CONTRACT — frontend clients switch on them to render
    // feature-specific UX. Do NOT rename without a corresponding contract update.
    private const string ErrorCodeTenantMissing = "auth.tid-missing";
    private const string ErrorCodeOidMissing = "auth.oid-missing";
    private const string ErrorCodeSessionIdRequired = "sessionId.required";
    private const string ErrorCodeSessionIdInvalid = "sessionId.invalid";
    private const string ErrorCodeTooManyFiles = "summarize.too-many-files";
    private const string ErrorCodeSessionNotFound = "summarize.session-not-found";
    private const string ErrorCodeFeatureDisabled = "summarize.feature-disabled";
    private const string ErrorCodeInternalError = "summarize.internal-error";

    /// <summary>
    /// Registers <c>POST /api/ai/chat/sessions/{sessionId}/summarize</c> on the supplied
    /// endpoint route builder. Called from
    /// <c>EndpointMappingExtensions.MapDomainEndpoints</c> adjacent to
    /// <c>MapChatEndpoints()</c>. ZERO new lines in <c>Program.cs</c> (ADR-010 + R5 §3.3).
    /// </summary>
    public static IEndpointRouteBuilder MapSummarizeSessionEndpoint(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/ai/chat")
            .RequireAuthorization()
            .RequireRateLimiting("ai-context")
            .WithTags("AI Chat");

        group.MapPost("/sessions/{sessionId}/summarize", SummarizeAsync)
            .AddSessionOwnershipFilter()
            .AddAiAuthorizationFilter()
            .WithName("SummarizeChatSession")
            .WithSummary("Summarize files uploaded into a chat session (catalog-driven, FR-P1-01)")
            .WithDescription(
                "Direct entry point for the catalog-driven chat-summarize capability. Resolves " +
                "the chat-summarize Binding row and delegates to the ONE dispatch seam " +
                "(SessionDispatchOrchestrator), which executes the SUM-CHAT@v1 prompted Action " +
                "via ActionRunner + PromptSchemaRenderer and streams AnalysisChunk SSE events " +
                "(a terminal 'complete' chunk carrying the structured DocumentAnalysisResult, " +
                "followed by the Binding's transition chips; the client synthesizes per-field " +
                "workspace deltas from the result).")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    /// <summary>
    /// Handler for <c>POST /api/ai/chat/sessions/{sessionId}/summarize</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Returns <see cref="Task"/> (NOT <see cref="Task{IResult}"/>) — for SSE streaming we
    /// take control of <see cref="HttpResponse"/> directly: set <c>text/event-stream</c>
    /// content-type, write the response body, and never return an <see cref="IResult"/>
    /// for the happy path. For pre-stream validation errors we write a JSON ProblemDetails
    /// body to the response manually (cannot return <see cref="IResult"/> from a void
    /// handler).
    /// </para>
    /// <para>
    /// Pattern mirror: combines <see cref="Insights.InsightsAssistantEndpoint"/> (auth
    /// claim extraction + ProblemDetails errorCode shape) with
    /// <see cref="ChatEndpoints.SendMessageAsync"/> (SSE streaming write-loop).
    /// </para>
    /// </remarks>
    private static async Task SummarizeAsync(
        string sessionId,
        [FromBody] SummarizeSessionRequest? body,
        HttpContext httpContext,
        SessionDispatchOrchestrator orchestrator,
        Services.Ai.PublicContracts.IConsumerRoutingService consumerRouting,
        ILogger<SummarizeSessionRequest> logger)
    {
        // Use HttpContext.RequestAborted for cancellation — propagates client disconnects.
        // Per ADR-028 + R5 §10: NEVER snapshot a closure-captured token; the dispatch seam
        // resolves OBO tokens via DI inside its dependencies on every call.
        var cancellationToken = httpContext.RequestAborted;
        var response = httpContext.Response;
        var correlationId = httpContext.TraceIdentifier;

        // ─── Pre-stream validation — ProblemDetails (ADR-019) ──────────────────────────
        // These errors are written as application/problem+json BEFORE we set SSE headers.

        // Route param empty/missing — defensive (routing already requires non-empty).
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            await WriteProblemDetailsAsync(
                response, StatusCodes.Status400BadRequest, "Bad Request",
                "'sessionId' route parameter is required.",
                ErrorCodeSessionIdRequired, correlationId, cancellationToken);
            return;
        }

        // GUID-format validation. Session IDs are GUIDs per task 004 ChatSession.SessionId.
        if (!Guid.TryParse(sessionId, out _))
        {
            await WriteProblemDetailsAsync(
                response, StatusCodes.Status400BadRequest, "Bad Request",
                "'sessionId' must be a valid GUID.",
                ErrorCodeSessionIdInvalid, correlationId, cancellationToken);
            return;
        }

        // NFR-02 defense-in-depth — 20-file cap. The orchestrator also enforces; this
        // surfaces the violation as a 400 with stable errorCode (orchestrator would throw
        // ArgumentException which we'd otherwise have to map).
        if (body?.FileIds is { Count: > 20 })
        {
            await WriteProblemDetailsAsync(
                response, StatusCodes.Status400BadRequest, "Bad Request",
                $"Too many fileIds in request: {body.FileIds.Count}. The per-session cap is 20.",
                ErrorCodeTooManyFiles, correlationId, cancellationToken);
            return;
        }

        // ─── Auth context — derive tenantId + oid from claims (mirror InsightsAssistantEndpoint) ──
        var tenantId = httpContext.User.FindFirst("tid")?.Value
            ?? httpContext.User.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value;
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            await WriteProblemDetailsAsync(
                response, StatusCodes.Status401Unauthorized, "Unauthorized",
                "Tenant identity ('tid' claim) not found in authentication token.",
                ErrorCodeTenantMissing, correlationId, cancellationToken);
            return;
        }

        var callerOid = CallerResolution.ResolveObjectId(httpContext.User);
        if (string.IsNullOrWhiteSpace(callerOid))
        {
            await WriteProblemDetailsAsync(
                response, StatusCodes.Status401Unauthorized, "Unauthorized",
                "User identity ('oid' claim) not found in authentication token.",
                ErrorCodeOidMissing, correlationId, cancellationToken);
            return;
        }

        // ─── Resolve the chat-summarize Binding (ADR-039: the Binding table is THE ────
        // routing surface) and build the dispatch-seam request. FR-P3-05 (task 044): the
        // summarize-named orchestrator shell was deleted; this endpoint is now a 4th
        // caller of the ONE dispatch seam. The optional 'style' body member is accepted
        // for wire compatibility but has no executor effect (the Action's JPS prompt owns
        // output style since the FR-P1-01 cutover).
        Services.Ai.PublicContracts.Binding? binding = null;
        try
        {
            binding = await consumerRouting
                .ResolveBindingAsync(
                    Services.Ai.PublicContracts.ConsumerTypes.ChatSummarize,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (FeatureDisabledException fde)
        {
            logger.LogDebug(
                "[SUMMARIZE-SESSION] Feature disabled at Binding resolution. errorCode={ErrorCode} tenant={TenantId} session={SessionId}",
                fde.ErrorCode, tenantId, sessionId);
            await WriteIResultAsync(httpContext, fde.AsFeatureDisabled503());
            return;
        }

        if (binding is null || binding.ActionId is null || binding.ActionId.Value == Guid.Empty)
        {
            // Operator-actionable log; generic wire detail (ADR-019 — no config internals leak).
            logger.LogError(
                "[SUMMARIZE-SESSION] chat-summarize has no enabled Binding row with an Action target. " +
                "Seed/enable the sprk_playbookconsumer row (sprk_consumertype='chat-summarize', " +
                "sprk_enabled=true) and set its sprk_action lookup to the SUM-CHAT@v1 row — the " +
                "Binding table is the only routing surface (ADR-039). tenant={TenantId} session={SessionId}",
                tenantId, sessionId);
            await WriteProblemDetailsAsync(
                response, StatusCodes.Status500InternalServerError, "Internal Server Error",
                "The summarize capability is not configured. See server logs for details.",
                ErrorCodeInternalError, correlationId, cancellationToken);
            return;
        }

        System.Text.Json.JsonElement? args = body?.FileIds is { Count: > 0 }
            ? JsonSerializer.SerializeToElement(new { fileIds = body.FileIds }, s_jsonOptions)
            : null;

        // FR-P4-05 per-tenant metering scope (task 054): /summarize is a Click-path
        // caller of the ONE dispatch seam — attribution per tenant/user/entry-path=click
        // via the ambient AiMeteringContext (identifiers only, NFR-07).
        using var meteringScope = Sprk.Bff.Api.Telemetry.AiMeteringContext.Begin(
            tenantId, callerOid, Sprk.Bff.Api.Telemetry.AiMeteringContext.EntryPathClick);

        var request = new SessionDispatchRequest(
            TenantId: tenantId,
            SessionId: sessionId,
            BindingId: binding.BindingId,
            Args: args,
            CorrelationId: correlationId);

        logger.LogInformation(
            "[SUMMARIZE-SESSION] Start tenant={TenantId} session={SessionId} oid={Oid} fileIds={FileIdCount} bindingId={BindingId} correlationId={CorrelationId}",
            tenantId, sessionId, callerOid, body?.FileIds?.Count ?? 0, binding.BindingId, correlationId);

        // ─── Probe the dispatch seam: catch early synchronous-failure modes BEFORE ────
        // setting SSE headers so we can return a normal JSON ProblemDetails. DispatchAsync
        // SHOULD yield AnalysisChunk.FromError instead of throwing for runtime errors, but:
        //   - InvalidOperationException("session not found") is documented on the seam;
        //   - DispatchRejectedException covers catalog-resolution rejections (should not
        //     fire here — we resolved the Binding above — defensive mapping kept)
        //   - FeatureDisabledException can propagate through the seam's deps if a
        //     downstream Null-Object service is wired up (ADR-018/ADR-032)
        //   - ArgumentException (NFR-02 cap) is defensive; we filter > 20 above
        //   - Generic Exception: log + 500
        //
        // We MoveNext() once to detect synchronous throws, then stream from there.
        IAsyncEnumerator<AnalysisChunk>? enumerator = null;
        bool hasFirst = false;
        AnalysisChunk first = default!;
        ExceptionDispatchInfo? earlyFailure = null;

        try
        {
            enumerator = orchestrator.DispatchAsync(request, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            hasFirst = await enumerator.MoveNextAsync().ConfigureAwait(false);
            if (hasFirst)
            {
                first = enumerator.Current;
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnect / cancellation BEFORE any byte was written. Nothing to
            // surface — just dispose and return.
            if (enumerator is not null)
            {
                try { await enumerator.DisposeAsync().ConfigureAwait(false); } catch { /* cleanup-tail */ }
            }
            return;
        }
        catch (Exception ex)
        {
            earlyFailure = ExceptionDispatchInfo.Capture(ex);
        }

        // ─── Map early synchronous failures to ProblemDetails (BEFORE SSE headers set) ──
        if (earlyFailure is not null)
        {
            // Dispose the enumerator if we got one before the throw.
            if (enumerator is not null)
            {
                try { await enumerator.DisposeAsync().ConfigureAwait(false); } catch { /* cleanup-tail */ }
            }

            var ex = earlyFailure.SourceException;

            // FeatureDisabledException FIRST per ADR-032 P3 pattern (mirrors
            // InsightsAssistantEndpoint line 205).
            if (ex is FeatureDisabledException fde)
            {
                logger.LogDebug(
                    "[SUMMARIZE-SESSION] Feature disabled. errorCode={ErrorCode} tenant={TenantId} session={SessionId}",
                    fde.ErrorCode, tenantId, sessionId);
                // Use the canonical helper for kill-switch shape (ADR-018/ADR-019).
                await WriteIResultAsync(httpContext, fde.AsFeatureDisabled503());
                return;
            }

            // The dispatch seam rejects at the catalog-resolution boundary with a stable
            // errorCode + status (defensive — the Binding was resolved above, but the
            // by-id re-load inside the seam can still race a disable).
            if (ex is DispatchRejectedException dre)
            {
                logger.LogWarning(
                    "[SUMMARIZE-SESSION] Dispatch rejected. errorCode={ErrorCode} status={Status} tenant={TenantId} session={SessionId}",
                    dre.ErrorCode, dre.StatusCode, tenantId, sessionId);
                await WriteProblemDetailsAsync(
                    response, dre.StatusCode,
                    dre.StatusCode == StatusCodes.Status404NotFound ? "Not Found" : "Unprocessable Entity",
                    dre.Message, dre.ErrorCode, correlationId, cancellationToken);
                return;
            }

            // The dispatch seam throws InvalidOperationException with "not found" ONLY for
            // session-not-found (catalog-resolution failure messages deliberately avoid
            // the phrase). Map to 404.
            if (ex is InvalidOperationException ioe && ioe.Message.Contains("not found", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation(
                    "[SUMMARIZE-SESSION] Session not found tenant={TenantId} session={SessionId}",
                    tenantId, sessionId);
                await WriteProblemDetailsAsync(
                    response, StatusCodes.Status404NotFound, "Not Found",
                    "The chat session was not found.",
                    ErrorCodeSessionNotFound, correlationId, cancellationToken);
                return;
            }

            // The session could not be read when the result was saved: nothing was stored, the client can retry.
            if (ex is SdapProblemException { Code: SessionPersistenceService.StoreUnavailableCode } unavailable)
            {
                logger.LogWarning(
                    "[SUMMARIZE-SESSION] Session store unavailable. errorCode={ErrorCode} tenant={TenantId} session={SessionId}",
                    unavailable.Code, tenantId, sessionId);
                await WriteIResultAsync(httpContext, SessionOwnershipFilterExtensions.SessionStoreUnavailable(httpContext));
                return;
            }

            // ArgumentException from orchestrator input validation (NFR-02 cap, empty
            // tenant, empty session). Map to 400 with a generic shape — we already
            // pre-validated GUID + 20-file cap, so this is defense-in-depth.
            if (ex is ArgumentException)
            {
                logger.LogWarning(ex,
                    "[SUMMARIZE-SESSION] Orchestrator argument validation failed tenant={TenantId} session={SessionId}",
                    tenantId, sessionId);
                await WriteProblemDetailsAsync(
                    response, StatusCodes.Status400BadRequest, "Bad Request",
                    "Summarize request validation failed.",
                    ErrorCodeSessionIdInvalid, correlationId, cancellationToken);
                return;
            }

            // Catch-all 500 — log full exception detail; do NOT leak to wire (ADR-019).
            logger.LogError(ex,
                "[SUMMARIZE-SESSION] Orchestrator failed (pre-stream) tenant={TenantId} session={SessionId}",
                tenantId, sessionId);
            await WriteProblemDetailsAsync(
                response, StatusCodes.Status500InternalServerError, "Internal Server Error",
                "Failed to start the Summarize stream. See server logs for details.",
                ErrorCodeInternalError, correlationId, cancellationToken);
            return;
        }

        // ─── SSE response headers — set BEFORE writing the response body ──────────────
        // X-Accel-Buffering: no — prevent reverse-proxy buffering so each chunk reaches
        // the client immediately (matches ChatEndpoints.SendMessageAsync line 371).
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers.Connection = "keep-alive";
        response.Headers["X-Accel-Buffering"] = "no";

        // ─── Stream the (already-pulled) first chunk + remaining chunks ───────────────
        try
        {
            if (hasFirst)
            {
                await WriteSseChunkAsync(response, first, cancellationToken);
            }

            while (enumerator is not null)
            {
                bool moveNext;
                try
                {
                    moveNext = await enumerator.MoveNextAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Client disconnected mid-stream. No further bytes to write.
                    break;
                }
                catch (Exception ex)
                {
                    // Mid-stream exception escaped the orchestrator's per-token try-catch
                    // (which yields FromError + terminates). Defensive: emit an error
                    // chunk + terminate. The orchestrator's invariant should prevent
                    // this, but we never let the SSE stream just die without a marker.
                    logger.LogError(ex,
                        "[SUMMARIZE-SESSION] Mid-stream exception escaped orchestrator tenant={TenantId} session={SessionId}",
                        tenantId, sessionId);
                    try
                    {
                        await WriteSseChunkAsync(response,
                            AnalysisChunk.FromError("The summarization stream was interrupted."),
                            CancellationToken.None);
                    }
                    catch { /* response may already be in an unwritable state */ }
                    break;
                }

                if (!moveNext) break;
                await WriteSseChunkAsync(response, enumerator.Current, cancellationToken);
            }
        }
        finally
        {
            if (enumerator is not null)
            {
                try { await enumerator.DisposeAsync().ConfigureAwait(false); } catch { /* cleanup-tail */ }
            }
        }

        logger.LogInformation(
            "[SUMMARIZE-SESSION] Stream complete tenant={TenantId} session={SessionId} correlationId={CorrelationId}",
            tenantId, sessionId, correlationId);
    }

    // ─── SSE write helper — `data: {json}\n\n` per SSE format ──────────────────────
    // Internal (not private): DispatchSessionEndpoint reuses THIS writer so the two
    // AnalysisChunk streams share one serialization implementation (task 023b).
    internal static async Task WriteSseChunkAsync(
        HttpResponse response,
        AnalysisChunk chunk,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(chunk, s_jsonOptions);
        var sse = $"data: {json}\n\n";
        await response.WriteAsync(sse, cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    // ─── ProblemDetails writer — for pre-stream validation/auth errors ─────────────
    // Pre-stream we haven't set SSE headers; write a standard application/problem+json
    // body. ADR-019 conformance: stable errorCode + correlationId extensions; no PII.
    // Internal (not private): DispatchSessionEndpoint reuses THIS writer (task 023b).
    internal static async Task WriteProblemDetailsAsync(
        HttpResponse response,
        int statusCode,
        string title,
        string detail,
        string errorCode,
        string correlationId,
        CancellationToken cancellationToken)
    {
        response.StatusCode = statusCode;
        response.ContentType = "application/problem+json";

        var problem = new
        {
            type = ResolveRfcType(statusCode),
            title,
            status = statusCode,
            detail,
            errorCode,
            correlationId
        };

        var json = JsonSerializer.Serialize(problem, s_jsonOptions);
        await response.WriteAsync(json, cancellationToken).ConfigureAwait(false);
    }

    // ─── IResult writer for FeatureDisabledException 503 path ──────────────────────
    // The canonical helper FeatureDisabledResults.AsFeatureDisabled503 returns IResult.
    // Our handler is void Task (so we can take ownership of SSE writes), so we manually
    // execute the IResult against the HttpContext to write its body.
    private static async Task WriteIResultAsync(HttpContext httpContext, IResult result)
    {
        await result.ExecuteAsync(httpContext).ConfigureAwait(false);
    }

    private static string ResolveRfcType(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => "https://tools.ietf.org/html/rfc7231#section-6.5.1",
        StatusCodes.Status401Unauthorized => "https://tools.ietf.org/html/rfc7235#section-3.1",
        StatusCodes.Status403Forbidden => "https://tools.ietf.org/html/rfc7231#section-6.5.3",
        StatusCodes.Status404NotFound => "https://tools.ietf.org/html/rfc7231#section-6.5.4",
        StatusCodes.Status500InternalServerError => "https://tools.ietf.org/html/rfc7231#section-6.6.1",
        StatusCodes.Status503ServiceUnavailable => "https://errors.spaarke.com/feature-disabled",
        _ => "about:blank"
    };
}

/// <summary>
/// Optional request body for <c>POST /api/ai/chat/sessions/{sessionId}/summarize</c>.
/// </summary>
/// <param name="FileIds">
/// Optional subset of <see cref="Models.Ai.Chat.ChatSession.UploadedFiles"/> to summarize
/// (max 20 per NFR-02). When omitted, the orchestrator defaults to ALL files in the session
/// manifest (FR-08).
/// </param>
/// <remarks>
/// <para>
/// A <c>Style</c> property was REMOVED here (2026-09-03, r8 dead-wire audit). It was declared and
/// documented as "passed through to the system prompt", but nothing read it: the handler serializes
/// only <c>fileIds</c> into the dispatch args, no client ever sent it, and no test covered it. A caller
/// setting <c>style</c> got silent no-op behaviour from a field the contract advertised.
/// </para>
/// <para>
/// It was deleted rather than implemented, and the distinction is the point. Threading a free-text
/// caller string into a system prompt is exactly what ADR-039's CLOSED structured-operand vocabulary
/// exists to prevent — so the property was not merely dead, it advertised a capability the architecture
/// forbids. "Implement the documented behaviour" would have been the wrong repair. A summary style, if
/// ever wanted, belongs in the Action/Binding row as a bounded enum, not as free text on the wire.
/// </para>
/// </remarks>
public sealed record SummarizeSessionRequest(
    IReadOnlyList<string>? FileIds = null);
