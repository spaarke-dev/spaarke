using System.Threading.RateLimiting;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Authentication;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI registration module for rate limiting policies (ADR-009, ADR-010).
/// Defines per-user/per-IP traffic control policies for Graph, Dataverse, upload, AI, anonymous access and the
/// liveness probes.
/// </summary>
public static class RateLimitingModule
{
    /// <summary>The "mcp" policy name, used by <c>McpEndpoints</c>.</summary>
    internal const string McpPolicyName = "mcp";

    /// <summary>The "mcp" policy's permits per caller per minute.</summary>
    internal const int McpPermitLimit = 60;

    /// <summary>The import application's calls of the answer routes per minute, all of them together ("job-submission").</summary>
    internal const int ImportAnswersPermitLimit = 60;

    /// <summary>The import application's calls of the answer routes at one time.</summary>
    internal const int ImportAnswersConcurrencyLimit = 4;

    /// <summary>
    /// Adds rate limiting services with the named policies below and a ProblemDetails rejection handler.
    /// </summary>
    public static IServiceCollection AddRateLimitingModule(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            // 1. Graph Read Operations - High volume, sliding window
            options.AddPolicy("graph-read", context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetSlidingWindowLimiter(userId, _ => new SlidingWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 100,
                    QueueLimit = 10,
                    SegmentsPerWindow = 6
                });
            });

            // 2. Graph Write Operations - Lower volume, token bucket for burst
            options.AddPolicy("graph-write", context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetTokenBucketLimiter(userId, _ => new TokenBucketRateLimiterOptions
                {
                    TokenLimit = 20,
                    TokensPerPeriod = 10,
                    ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                    QueueLimit = 5
                });
            });

            // 3. Dataverse Query Operations - Moderate volume, sliding window
            options.AddPolicy("dataverse-query", context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetSlidingWindowLimiter(userId, _ => new SlidingWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 50,
                    QueueLimit = 5,
                    SegmentsPerWindow = 4
                });
            });

            // 3b. Metadata Query Operations - Very high volume with L1 cache
            options.AddPolicy("metadata-query", context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetSlidingWindowLimiter(userId, _ => new SlidingWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 200,
                    QueueLimit = 10,
                    SegmentsPerWindow = 6
                });
            });

            // 4. Heavy Operations - File uploads, strict concurrency
            options.AddPolicy("upload-heavy", context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetConcurrencyLimiter(userId, _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = 5,
                    QueueLimit = 10
                });
            });

            // 5. Job Submission - Rate-sensitive, fixed window. The import application's calls of its answer routes have a
            //    window of their own, per application id; every other call has the caller's.
            options.AddPolicy("job-submission", context =>
            {
                if (OwnerAnswersAuthorizationFilter.ImportApplicationOf(context) is { } applicationId)
                {
                    return RateLimitPartition.Get($"import-answers:{applicationId}", _ => ImportAnswersLimiter());
                }

                var userId = GetUserId(context);
                return RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 10,
                    QueueLimit = 2
                });
            });

            // 6. Anonymous/Unauthenticated - Very restrictive, fixed window
            options.AddPolicy("anonymous", context =>
            {
                var ipAddress = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetFixedWindowLimiter(ipAddress, _ => new FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 10,
                    QueueLimit = 0
                });
            });

            // 6d. Liveness probes - GET /healthz, /healthz/catalog and /ping ONLY (owner round 14 item 1,
            //     unified-access-control-r2 task 167). They stay rate limited per client IP (round 12 item 1:
            //     an anonymous route's compensating control is mandatory), but on a budget no legitimate
            //     poller reaches: the App Service health check (1/min/instance), the slot-swap warm-up ping
            //     (a 429 there STOPS the swap), and the pollers at a 5-second cadence (Deploy-BffApi.ps1,
            //     the control plane's H9 probe and Rotate-RedisKey.ps1, 24 x 5 s = 12/min). Under "anonymous"
            //     (10/min fixed window) a 5-second poller lost its 11th and 12th polls of a window, so a
            //     production verify could roll back a good deploy (or a Redis key rotation roll itself back)
            //     when the app turned healthy in the poller's last ~10 s.
            //     Sliding window, no queue: a probe is answered or refused at once, never
            //     held. Every other anonymous route keeps the strict "anonymous" policy above — the guard
            //     (RouteAuthorizationGuardTests) pins this policy to exactly these three routes.
            options.AddPolicy("health-probe", context =>
            {
                var ipAddress = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetSlidingWindowLimiter(ipAddress, _ => new SlidingWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 120,
                    QueueLimit = 0,
                    SegmentsPerWindow = 6
                });
            });

            // 6a. Webhook (HMAC-signed) - Loose per-IP cap for Microsoft Graph / Dataverse
            //     change notifications. These callers MAY burst (e.g., 100 messages in a
            //     few seconds when a subscription replays) but are constrained by the source
            //     platforms' own delivery throttles. We allow 600 req/min per source IP
            //     so a legitimate burst never trips the limiter, while a hostile sender
            //     forging the IP cannot DoS the whole service. HMAC validation
            //     (WebhookSignatureFilter) is the primary gate; this is defense in depth.
            //     Task AUTHV2-049.
            options.AddPolicy("webhook-graph", context =>
            {
                var ipAddress = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetSlidingWindowLimiter(ipAddress, _ => new SlidingWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 600,
                    QueueLimit = 0,
                    SegmentsPerWindow = 6
                });
            });

            // 6b. API key (admin) - Per-scheme cap for the BuilderAdmin API key.
            //     Used by admin CLI/scripts that drive the builder-scope import endpoints.
            //     Keyed on the auth_scheme claim emitted by ApiKeyAuthenticationHandler
            //     (NOT user oid — these callers have no user identity). Falling back to
            //     the source IP for any path that uses this policy outside an API-key flow.
            //     Task AUTHV2-049.
            options.AddPolicy("api-key-admin", context =>
            {
                var partitionKey = context.User?.FindFirst("auth_scheme")?.Value
                    ?? context.Connection.RemoteIpAddress?.ToString()
                    ?? "unknown";
                return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 60,
                    QueueLimit = 5
                });
            });

            // 6c. API key (RAG) - Per-scheme cap for the RAG indexing API key.
            //     Used by background-job enqueue endpoint that drives bulk indexing.
            //     Higher PermitLimit than api-key-admin because background enqueue is
            //     legitimately bursty (one-shot bulk runs may enqueue hundreds of items
            //     in a minute). Keyed on auth_scheme so all callers presenting the same
            //     key share the bucket — appropriate for a service-to-service contract.
            //     Task AUTHV2-049.
            options.AddPolicy("api-key-rag", context =>
            {
                var partitionKey = context.User?.FindFirst("auth_scheme")?.Value
                    ?? context.Connection.RemoteIpAddress?.ToString()
                    ?? "unknown";
                return RateLimitPartition.GetSlidingWindowLimiter(partitionKey, _ => new SlidingWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 300,
                    QueueLimit = 10,
                    SegmentsPerWindow = 6
                });
            });

            // 7. AI Streaming - Strict limit for costly AI operations
            options.AddPolicy("ai-stream", context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetSlidingWindowLimiter(userId, _ => new SlidingWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 10,
                    QueueLimit = 2,
                    SegmentsPerWindow = 6
                });
            });

            // 8. AI Upload - Strict limit for document uploads (ADR-016: 5 uploads/minute/user)
            options.AddPolicy("ai-upload", context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 5,
                    QueueLimit = 0
                });
            });

            // 9. AI Batch - Moderate limit for background summarization enqueue
            options.AddPolicy("ai-batch", context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetSlidingWindowLimiter(userId, _ => new SlidingWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 20,
                    QueueLimit = 5,
                    SegmentsPerWindow = 4
                });
            });

            // 10. AI Persist - SPE persistence operations (ADR-016: 20 req/min/user)
            options.AddPolicy("ai-persist", context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 20,
                    QueueLimit = 2
                });
            });

            // 11. AI Export - Word/PDF export operations (ADR-016: 10 exports/min/user)
            options.AddPolicy("ai-export", context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 10,
                    QueueLimit = 2
                });
            });

            // (Former policy 12 "ai-indexing" was DELETED by ai-architecture-redesign-r1
            // task 035 / FR-P2-06 — its only consumer was the retired playbook-embeddings
            // trigger endpoint.)

            // 13. AI Context - Read-heavy context resolution endpoints (ADR-016: 60 req/min/user)
            options.AddPolicy("ai-context", context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetSlidingWindowLimiter(userId, _ => new SlidingWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 60,
                    QueueLimit = 5,
                    SegmentsPerWindow = 6
                });
            });

            // 14. MCP - every /mcp/{area} request (spaarkeai-mcp-bff-api-r1 task 020, FR-01, ADR-016): 60 requests/min per caller,
            //     sliding window, no queue. One chat turn is 2-4 stateless calls (initialize, tools/list, tools/call) and a widget
            //     adds its own callServerTool calls, so a person at normal pace stays well under 60; a runaway widget or a looping
            //     model hits 429 (a refusal is answered at once, never held) while every other caller keeps their own budget. Keyed on the
            //     caller (GetUserId), so Copilot and Cowork traffic from different users never shares a bucket.
            options.AddPolicy(McpPolicyName, context =>
            {
                var userId = GetUserId(context);
                return RateLimitPartition.GetSlidingWindowLimiter(userId, _ => new SlidingWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = McpPermitLimit,
                    QueueLimit = 0,
                    SegmentsPerWindow = 6
                });
            });

            // ProblemDetails JSON response for rate limit rejections
            options.OnRejected = async (context, cancellationToken) =>
            {
                var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfterValue)
                    ? retryAfterValue.TotalSeconds
                    : 60;

                context.HttpContext.Response.Headers.RetryAfter = retryAfter.ToString();

                var problemDetails = new
                {
                    type = "https://tools.ietf.org/html/rfc6585#section-4",
                    title = "Too Many Requests",
                    status = 429,
                    detail = "Rate limit exceeded. Please retry after the specified duration.",
                    instance = context.HttpContext.Request.Path.Value,
                    retryAfter = $"{retryAfter} seconds"
                };

                // ADR-019: Response MUST use Content-Type: application/problem+json.
                // Serialize manually instead of using WriteAsJsonAsync, which would
                // override the content type to application/json.
                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.HttpContext.Response.ContentType = "application/problem+json; charset=utf-8";
                var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(problemDetails);
                await context.HttpContext.Response.Body.WriteAsync(json, cancellationToken);

                // ADR-015 (Tier 1 App Insights logs): identifiers, sizes, timings and reason codes only — never a
                // claim value. Identity.Name is the UPN/email, and the client IP is personal data the ADR's
                // allow-list does not include, so neither is logged. The caller is identified by the same opaque
                // key the limiter partitions by (oid, else sub); an unauthenticated caller has none.
                // TraceIdentifier correlates the entry with the request in the platform's own HTTP logs.
                // The policy name is not logged: OnRejectedContext does not carry it, and the only way to read it
                // is the endpoint's EnableRateLimitingAttribute, which RouteAuthorizationGuardTests bans from source
                // (RateLimitPoliciesAreAppliedOnlyOnAScannedChain). The path identifies the route and so its policy.
                var httpContext = context.HttpContext;
                var logger = httpContext.RequestServices.GetRequiredService<ILogger<Program>>();
                logger.LogWarning(
                    "Rate limit exceeded for {Path} by caller {CallerKey}. Retry after {RetryAfter}s. TraceId {TraceId}",
                    httpContext.Request.Path,
                    CallerResolution.ResolveOpaqueCallerKey(httpContext.User) ?? "anonymous",
                    retryAfter,
                    httpContext.TraceIdentifier);
            };
        });

        return services;
    }

    /// <summary>A call that finds no free place is refused before it counts in the window.</summary>
    private static RateLimiter ImportAnswersLimiter() => RateLimiter.CreateChained(
        new ConcurrencyLimiter(new ConcurrencyLimiterOptions { PermitLimit = ImportAnswersConcurrencyLimit, QueueLimit = 0 }),
        new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(1),
            PermitLimit = ImportAnswersPermitLimit,
            QueueLimit = 0
        }));

    private static string GetUserId(HttpContext context)
    {
        // A rate-limit PARTITION KEY is one of the few places `sub` is genuinely correct — it is stable
        // per (user, application), which is exactly what partitioning needs. Hence ResolveOpaqueCallerKey
        // rather than ResolveObjectId. This value must never reach Dataverse or an audit field.
        //
        // It previously read `FindFirst("oid") ?? FindFirst("sub")` with NEITHER mapped form. Under
        // inbound claim-type mapping (on by default, and on here) BOTH of those claims are renamed, so
        // both legs returned null and every caller fell through to the IP address — per-user rate
        // limiting had silently degraded to per-IP, sharing one bucket behind any NAT.
        return CallerResolution.ResolveOpaqueCallerKey(context.User)
               ?? context.Connection.RemoteIpAddress?.ToString()
               ?? "unknown";
    }
}
