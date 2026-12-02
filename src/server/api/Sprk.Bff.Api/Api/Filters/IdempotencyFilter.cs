using System.Buffers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Authentication;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>
/// Extension methods for adding IdempotencyFilter to endpoints.
/// Follows ADR-008 pattern of using endpoint filters for cross-cutting concerns.
/// </summary>
public static class IdempotencyFilterExtensions
{
    /// <summary>
    /// Adds idempotency support to an endpoint.
    /// Uses SHA256 hash of canonical request payload + user ID as idempotency key.
    /// Caches successful responses in Redis for 24 hours.
    /// </summary>
    /// <param name="builder">The route handler builder.</param>
    /// <returns>The builder for chaining.</returns>
    public static RouteHandlerBuilder AddIdempotencyFilter(this RouteHandlerBuilder builder)
    {
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var cache = context.HttpContext.RequestServices.GetRequiredService<ITenantCache>();
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<IdempotencyFilter>>();
            var filter = new IdempotencyFilter(cache, logger);
            return await filter.InvokeAsync(context, next);
        });
    }

    /// <summary>
    /// Adds idempotency support whose client-provided <c>X-Idempotency-Key</c> is BOUND to a value the route derives
    /// from the BOUND request (<paramref name="bindClientKeyTo"/>): the cached response is replayed only when the
    /// header AND that value match. A request for which the delegate returns <c>null</c> keeps the default behaviour.
    /// </summary>
    /// <remarks>
    /// Exists for a client key that does not name its payload (spaarkeai-word-add-in-r1 task 039). Such a key lets
    /// a DIFFERENT request under the same key be answered with the first one's cached response — the handler never
    /// runs, and the second request is silently dropped. Binding makes the key able to split two requests, never to
    /// merge them. The value comes from the bound endpoint ARGUMENTS, not the raw body: endpoint filters run after
    /// parameter binding, when the JSON body has already been consumed. If the delegate throws, the response cache
    /// is skipped for that request rather than replaying unverified.
    /// </remarks>
    /// <param name="builder">The route handler builder.</param>
    /// <param name="bindClientKeyTo">Returns the value the client key is bound to for this request, or null.</param>
    /// <param name="mayReplayResponse">
    /// Optional (task 047). Returns <c>false</c> for a request whose cached response must never be replayed, because
    /// whether it repeats an earlier request depends on state its key cannot see. Such a request still takes the
    /// in-flight lock, so a concurrent duplicate gets 409, but it is neither answered from nor written to the response
    /// cache. If the delegate throws, the response is not replayed. Null means every response may be replayed.
    /// </param>
    /// <returns>The builder for chaining.</returns>
    public static RouteHandlerBuilder AddIdempotencyFilter(
        this RouteHandlerBuilder builder,
        Func<EndpointFilterInvocationContext, string?> bindClientKeyTo,
        Func<EndpointFilterInvocationContext, bool>? mayReplayResponse = null)
    {
        ArgumentNullException.ThrowIfNull(bindClientKeyTo);
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var cache = context.HttpContext.RequestServices.GetRequiredService<ITenantCache>();
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<IdempotencyFilter>>();
            var filter = new IdempotencyFilter(cache, logger, bindClientKeyTo, mayReplayResponse);
            return await filter.InvokeAsync(context, next);
        });
    }

    /// <summary>
    /// Adds idempotency support with custom TTL.
    /// </summary>
    /// <param name="builder">The route handler builder.</param>
    /// <param name="ttl">Custom time-to-live for cached responses.</param>
    /// <returns>The builder for chaining.</returns>
    public static RouteHandlerBuilder AddIdempotencyFilter(this RouteHandlerBuilder builder, TimeSpan ttl)
    {
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var cache = context.HttpContext.RequestServices.GetRequiredService<ITenantCache>();
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<IdempotencyFilter>>();
            var filter = new IdempotencyFilter(cache, logger, ttl);
            return await filter.InvokeAsync(context, next);
        });
    }
}

/// <summary>
/// Endpoint filter that provides idempotency for POST endpoints.
/// Implements the idempotency specification from spec.md:
/// - SHA256 hash of canonical payload + user ID
/// - Redis storage with 24-hour TTL
/// - Returns cached response for duplicate requests
/// </summary>
/// <remarks>
/// Per ADR-008, this is implemented as an endpoint filter rather than global middleware.
/// Per ADR-009 (amended), uses <see cref="ITenantCache"/> (Redis wrapper) for cross-request caching
/// with mandatory tenant scoping (FR-05).
/// The in-flight lock is taken with <see cref="ITenantCache.TrySetIfAbsentAsync{T}"/>, so of two requests with the same
/// key that overlap, exactly one runs the handler and the other gets 409 (#3231; it was get-then-set, which let both run).
/// The lock holds a token new to each request and is released with <see cref="ITenantCache.RemoveIfValueAsync{T}"/>, only by
/// the request that took it, so a request whose lock expired does not delete a later request's lock (#3231).
/// Once a replayable request holds the lock it reads the response cache again, so a request that read "nothing cached" before
/// another with the same key ran and released replays that response instead of running the handler twice (#3231 review).
/// A cache fault still fails open: the request runs without idempotency, and releases no lock.
/// </remarks>
public class IdempotencyFilter : IEndpointFilter
{
    private readonly ITenantCache _cache;
    private readonly ILogger<IdempotencyFilter> _logger;
    private readonly TimeSpan _ttl;

    private static readonly TimeSpan DefaultTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(2);
    private const string IdempotencyRequestResource = "idempotency-request";
    private const string IdempotencyLockResource = "idempotency-lock";
    private const string IdempotencyKeyHeader = "X-Idempotency-Key";
    private const string IdempotencyStatusHeader = "X-Idempotency-Status";

    private static readonly JsonSerializerOptions CanonicalJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public IdempotencyFilter(ITenantCache cache, ILogger<IdempotencyFilter> logger)
        : this(cache, logger, DefaultTtl)
    {
    }

    public IdempotencyFilter(ITenantCache cache, ILogger<IdempotencyFilter> logger, TimeSpan ttl)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _ttl = ttl;
    }

    /// <summary>
    /// A filter whose client-provided key is bound to the value <paramref name="bindClientKeyTo"/> derives from the
    /// bound request, and whose response cache is skipped for requests <paramref name="mayReplayResponse"/> rejects —
    /// see
    /// <see cref="IdempotencyFilterExtensions.AddIdempotencyFilter(RouteHandlerBuilder, Func{EndpointFilterInvocationContext, string}, Func{EndpointFilterInvocationContext, bool})"/>.
    /// </summary>
    public IdempotencyFilter(
        ITenantCache cache,
        ILogger<IdempotencyFilter> logger,
        Func<EndpointFilterInvocationContext, string?> bindClientKeyTo,
        Func<EndpointFilterInvocationContext, bool>? mayReplayResponse = null)
        : this(cache, logger, DefaultTtl)
    {
        _bindClientKeyTo = bindClientKeyTo ?? throw new ArgumentNullException(nameof(bindClientKeyTo));
        _mayReplayResponse = mayReplayResponse;
    }

    /// <summary>Null = the default behaviour: a client key alone names the cache entry.</summary>
    private readonly Func<EndpointFilterInvocationContext, string?>? _bindClientKeyTo;

    /// <summary>Null = every response may be replayed (task 047).</summary>
    private readonly Func<EndpointFilterInvocationContext, bool>? _mayReplayResponse;

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;

        // Only apply idempotency to POST requests
        if (!HttpMethods.IsPost(httpContext.Request.Method))
        {
            return await next(context);
        }

        // Extract user ID for scoping
        var userId = GetUserId(httpContext);
        if (string.IsNullOrEmpty(userId))
        {
            _logger.LogWarning("Idempotency check skipped: no user ID available");
            return await next(context);
        }

        // Extract tenant ID for cache scoping (FR-05).
        var tenantId = GetTenantId(httpContext);

        // Check for client-provided idempotency key in header
        var clientProvidedKey = httpContext.Request.Headers[IdempotencyKeyHeader].FirstOrDefault();

        // Generate or use provided idempotency key
        string idempotencyKey;
        if (!string.IsNullOrEmpty(clientProvidedKey))
        {
            // Use client-provided key scoped by user ID
            idempotencyKey = $"{userId}:{clientProvidedKey}";
            _logger.LogDebug("Using client-provided idempotency key: {IdempotencyKey}", clientProvidedKey);

            // Opt-in (task 039): bind the client key to a value the route derives from the bound request, so a key
            // reused for a DIFFERENT payload misses the cache and reaches the handler instead of being answered
            // with the first payload's response.
            if (_bindClientKeyTo is not null)
            {
                var (resolved, binding) = TryResolveBinding(context, _bindClientKeyTo);
                if (!resolved)
                {
                    _logger.LogWarning(
                        "Idempotency response cache skipped: the binding for key {IdempotencyKey} could not be resolved",
                        clientProvidedKey);
                    return await next(context);
                }

                if (binding is not null)
                {
                    idempotencyKey = $"{idempotencyKey}:{binding}";
                }
            }
        }
        else
        {
            // Generate key from request body hash + user ID
            var generatedKey = await GenerateIdempotencyKeyAsync(httpContext, userId);
            if (generatedKey == null)
            {
                // Could not generate key (e.g., empty body), proceed without idempotency
                _logger.LogDebug("Idempotency check skipped: could not generate key from request body");
                return await next(context);
            }
            idempotencyKey = generatedKey;
        }

        var correlationId = httpContext.TraceIdentifier;

        // Task 047: a request the route marks non-replayable keeps the in-flight lock below, but never touches the
        // response cache: it is neither answered from it nor written to it.
        var replayable = _mayReplayResponse is null || MayReplayResponse(context, _mayReplayResponse);

        // Fail open on a CACHE fault only (095 review F5): the try below covers the cache read, never the handler. A handler
        // exception used to land in the catch that "proceeded without idempotency", which ran the handler a SECOND time and
        // surfaced only the second exception; the lock and cache-set helpers catch their own faults.
        string? cachedResponse;
        try
        {
            // Check for cached response
            cachedResponse = replayable
                ? await _cache.GetAsync<string>(
                    tenantId,
                    resource: IdempotencyRequestResource,
                    id: idempotencyKey,
                    version: 1,
                    ct: httpContext.RequestAborted)
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "Error during idempotency check for key {IdempotencyKey}, CorrelationId={CorrelationId}",
                idempotencyKey,
                correlationId);

            // On cache failure, proceed without idempotency (fail open). The handler has not run yet: this is its one run.
            return await next(context);
        }

        if (cachedResponse != null)
        {
            _logger.LogInformation(
                "Idempotent request detected: returning cached response for key {IdempotencyKey}, CorrelationId={CorrelationId}",
                idempotencyKey,
                correlationId);

            // Add header to indicate this is a cached response
            httpContext.Response.Headers[IdempotencyStatusHeader] = "cached";

            return DeserializeCachedResponse(cachedResponse);
        }

        // Try to acquire lock to prevent race conditions. The lock holds a token new to this request, so only this request can
        // release it (#3231). A cache fault fails open: the request runs without a lock it knows it holds. The take may still have
        // committed though its reply was lost (#3535), so when the request finishes it removes the lock by compare-and-delete of its own
        // token, as McpIdempotency does; that can never delete another request's lock.
        var lockToken = Guid.NewGuid().ToString("N");
        var lockOutcome = await TryAcquireLockAsync(tenantId, idempotencyKey, lockToken, httpContext.RequestAborted);
        if (lockOutcome == LockOutcome.Held)
        {
            _logger.LogWarning(
                "Request already being processed: idempotency key {IdempotencyKey} is locked, CorrelationId={CorrelationId}",
                idempotencyKey,
                correlationId);

            // Another request is processing with the same key
            // Return 409 Conflict to indicate concurrent processing
            return Results.Problem(
                title: "Request In Progress",
                detail: "A request with the same idempotency key is currently being processed. Please retry shortly.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = "OFFICE_IDEMPOTENCY_CONFLICT",
                    ["correlationId"] = correlationId
                });
        }

        try
        {
            // Read the response cache again now the lock is ours (#3231 review): a request that read "no response" and was then
            // descheduled while another with the same key took the lock, ran, cached and released, replays that response instead of
            // running the endpoint a second time. Only when this request may be replayed; a cache fault fails open (it runs).
            if (replayable && lockOutcome == LockOutcome.Taken)
            {
                var finishedMeanwhile = await TryReadCachedResponseAsync(tenantId, idempotencyKey, correlationId, httpContext.RequestAborted);
                if (finishedMeanwhile is not null)
                {
                    httpContext.Response.Headers[IdempotencyStatusHeader] = "cached";
                    return DeserializeCachedResponse(finishedMeanwhile);
                }
            }

            // Execute the endpoint, once. An exception it throws propagates to the caller unchanged.
            var result = await next(context);

            // Cache successful responses only — and never one the route marked non-replayable (task 047). A cache fault is
            // caught inside CacheResponseAsync.
            if (replayable && IsSuccessResponse(result))
            {
                // CancellationToken.None: the endpoint has already done its work, so a client that aborts now must not stop the response
                // from being kept (a retry would run the endpoint a second time). #3231 review.
                await CacheResponseAsync(tenantId, idempotencyKey, result, CancellationToken.None);
                _logger.LogDebug(
                    "Cached response for idempotency key {IdempotencyKey}, TTL={TtlHours}h",
                    idempotencyKey,
                    _ttl.TotalHours);
            }

            // Add header to indicate this is a new response
            httpContext.Response.Headers[IdempotencyStatusHeader] = "new";

            return result;
        }
        finally
        {
            // Release the lock only if this request took it, and only while it still holds this request's token (#3231): a
            // fail-open request, or one whose lock expired while it ran, must not delete the lock another request holds. A cache
            // fault is caught inside ReleaseLockAsync; the lock then expires.
            if (lockOutcome == LockOutcome.Taken)
            {
                await ReleaseLockAsync(tenantId, idempotencyKey, lockToken);
            }
            else if (lockOutcome == LockOutcome.Faulted)
            {
                // #3535: the take faulted, but it may have committed though its reply was lost. Remove the lock only while it holds this
                // request's own token, or retries with this key are refused 409 until it expires.
                await RemoveOrphanedLockAsync(tenantId, idempotencyKey, lockToken);
            }
        }
    }

    private enum LockOutcome
    {
        Taken,
        Held,
        Faulted,
    }

    /// <summary>The cached response under the key, or <c>null</c> when there is none or the read faulted (fail open, logged).</summary>
    private async Task<string?> TryReadCachedResponseAsync(string tenantId, string idempotencyKey, string correlationId, CancellationToken ct)
    {
        try
        {
            return await _cache.GetAsync<string>(tenantId, resource: IdempotencyRequestResource, id: idempotencyKey, version: 1, ct: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "Error re-reading the idempotency cache after taking the lock for key {IdempotencyKey}, CorrelationId={CorrelationId}",
                idempotencyKey,
                correlationId);
            return null;
        }
    }

    /// <summary>
    /// Task 047: whether the route allows this request's response to be replayed. A delegate that throws means
    /// "no": a request that could not be classified is never answered with a replay it might not deserve.
    /// </summary>
    private bool MayReplayResponse(
        EndpointFilterInvocationContext context,
        Func<EndpointFilterInvocationContext, bool> mayReplay)
    {
        try
        {
            return mayReplay(context);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to decide whether the response may be replayed; it will not be");
            return false;
        }
    }

    /// <summary>
    /// Resolves the value the client key is bound to (hashed, so any string is a safe cache-key segment).
    /// <c>Resolved = false</c> means the route's delegate threw — the caller then skips the response cache rather
    /// than replay a request it could not classify.
    /// </summary>
    private (bool Resolved, string? Binding) TryResolveBinding(
        EndpointFilterInvocationContext context,
        Func<EndpointFilterInvocationContext, string?> bind)
    {
        try
        {
            var value = bind(context);
            return value is null
                ? (true, null)
                : (true, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to resolve the binding for the client idempotency key");
            return (false, null);
        }
    }

    /// <summary>
    /// Generates an idempotency key from the request body and user ID.
    /// Uses SHA256 hash of canonical JSON payload.
    /// </summary>
    private async Task<string?> GenerateIdempotencyKeyAsync(HttpContext httpContext, string userId)
    {
        // Enable buffering so we can read the body multiple times
        httpContext.Request.EnableBuffering();

        try
        {
            // Read request body
            httpContext.Request.Body.Position = 0;
            using var reader = new StreamReader(
                httpContext.Request.Body,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 4096,
                leaveOpen: true);

            var body = await reader.ReadToEndAsync();
            httpContext.Request.Body.Position = 0; // Reset for downstream processing

            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            // Parse and re-serialize for canonical form (sorted keys, consistent formatting)
            var canonicalBody = GetCanonicalJson(body);
            if (canonicalBody == null)
            {
                return null;
            }

            // Create hash input: userId + canonical body + endpoint path
            var hashInput = $"{userId}:{httpContext.Request.Path}:{canonicalBody}";

            // Compute SHA256 hash
            var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(hashInput));
            var hashString = Convert.ToHexString(hashBytes).ToLowerInvariant();

            return hashString;
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to parse request body for idempotency key generation");
            return null;
        }
    }

    /// <summary>
    /// Converts JSON to canonical form (sorted keys, no whitespace).
    /// </summary>
    private static string? GetCanonicalJson(string json)
    {
        try
        {
            // Parse and re-serialize to get consistent formatting
            using var doc = JsonDocument.Parse(json);
            return SerializeCanonical(doc.RootElement);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Recursively serializes a JSON element with sorted object keys.
    /// </summary>
    private static string SerializeCanonical(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => SerializeCanonicalObject(element),
            JsonValueKind.Array => SerializeCanonicalArray(element),
            _ => element.GetRawText()
        };
    }

    private static string SerializeCanonicalObject(JsonElement element)
    {
        var properties = element.EnumerateObject()
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => $"\"{p.Name}\":{SerializeCanonical(p.Value)}");

        return "{" + string.Join(",", properties) + "}";
    }

    private static string SerializeCanonicalArray(JsonElement element)
    {
        var items = element.EnumerateArray()
            .Select(SerializeCanonical);

        return "[" + string.Join(",", items) + "]";
    }

    private static string? GetUserId(HttpContext httpContext)
    {
        // Order matters: NameIdentifier carries `sub` under inbound claim mapping and is ALWAYS
        // present, so the former `?? oid` tail was unreachable. See CallerResolution.
        return CallerResolution.ResolveObjectId(httpContext.User);
    }

    private static string GetTenantId(HttpContext httpContext)
    {
        var tid = httpContext.User.FindFirst("tid")?.Value
            ?? httpContext.User.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value;
        return string.IsNullOrWhiteSpace(tid) ? "anonymous" : tid;
    }

    private async Task<LockOutcome> TryAcquireLockAsync(string tenantId, string idempotencyKey, string lockToken, CancellationToken cancellationToken)
    {
        try
        {
            // Atomic set-if-absent (#3231): of two requests racing for one key, exactly one creates the lock. A get followed by a
            // set let both see "no lock" within one round trip and both run the handler.
            return await _cache.TrySetIfAbsentAsync<string>(
                tenantId,
                resource: IdempotencyLockResource,
                id: idempotencyKey,
                version: 1,
                value: lockToken,
                ttl: LockDuration,
                ct: cancellationToken)
                ? LockOutcome.Taken
                : LockOutcome.Held;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to acquire idempotency lock for key {IdempotencyKey}", idempotencyKey);
            // Fail open - allow request to proceed (without a lock of its own to release)
            return LockOutcome.Faulted;
        }
    }

    private async Task ReleaseLockAsync(string tenantId, string idempotencyKey, string lockToken)
    {
        try
        {
            // Compare-and-delete (#3231): removed only while it still holds this request's token.
            // Not the request's token: a client that aborted has still run the handler, and its lock must be freed, or the retry is
            // refused 409 until the lock expires (as McpIdempotency does).
            if (!await _cache.RemoveIfValueAsync(
                tenantId,
                resource: IdempotencyLockResource,
                id: idempotencyKey,
                version: 1,
                expected: lockToken,
                ct: CancellationToken.None))
            {
                _logger.LogWarning(
                    "Idempotency lock for key {IdempotencyKey} had expired before the request finished (it ran longer than {LockDuration}); another request with this key may have run meanwhile. Its current holder's lock was left in place.",
                    idempotencyKey,
                    LockDuration);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to release idempotency lock for key {IdempotencyKey}", idempotencyKey);
            // Lock will expire automatically
        }
    }

    /// <summary>
    /// After a lock take that faulted (#3535): removes the lock only if it holds this request's token (the take committed though its
    /// reply was lost). The token is new to this request, so this never deletes another request's lock. On
    /// <see cref="CancellationToken.None"/>, as <see cref="ReleaseLockAsync"/>. Best effort: a fault is logged and the lock expires.
    /// </summary>
    private async Task RemoveOrphanedLockAsync(string tenantId, string idempotencyKey, string lockToken)
    {
        try
        {
            await _cache.RemoveIfValueAsync(
                tenantId,
                resource: IdempotencyLockResource,
                id: idempotencyKey,
                version: 1,
                expected: lockToken,
                ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Removing a possibly orphaned idempotency lock for key {IdempotencyKey} failed; it will expire", idempotencyKey);
        }
    }

    private static bool IsSuccessResponse(object? result)
    {
        return result switch
        {
            IStatusCodeHttpResult statusCodeResult =>
                statusCodeResult.StatusCode is >= 200 and < 300,
            IResult => true, // Assume success for other IResult types
            _ => result != null
        };
    }

    private async Task CacheResponseAsync(string tenantId, string idempotencyKey, object? result, CancellationToken cancellationToken)
    {
        try
        {
            var response = SerializeResponse(result);
            if (response == null)
            {
                return;
            }

            await _cache.SetAsync<string>(
                tenantId,
                resource: IdempotencyRequestResource,
                id: idempotencyKey,
                version: 1,
                value: response,
                ttl: _ttl,
                ct: cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to cache response for idempotency key {IdempotencyKey}", idempotencyKey);
        }
    }

    private static string? SerializeResponse(object? result)
    {
        if (result == null)
        {
            return null;
        }

        var response = new CachedIdempotencyResponse
        {
            ResultType = result.GetType().FullName ?? result.GetType().Name
        };

        // Extract the value and status code from different result types
        switch (result)
        {
            case IValueHttpResult valueResult:
                response.Value = valueResult.Value;
                if (result is IStatusCodeHttpResult statusResult)
                {
                    response.StatusCode = statusResult.StatusCode ?? 200;
                }
                break;

            case IStatusCodeHttpResult statusCodeResult:
                response.StatusCode = statusCodeResult.StatusCode ?? 200;
                break;

            default:
                response.Value = result;
                break;
        }

        return JsonSerializer.Serialize(response, CanonicalJsonOptions);
    }

    private static IResult DeserializeCachedResponse(string cachedJson)
    {
        var cached = JsonSerializer.Deserialize<CachedIdempotencyResponse>(cachedJson, CanonicalJsonOptions);
        if (cached == null)
        {
            return Results.StatusCode(500);
        }

        // Determine the appropriate result type based on status code
        return cached.StatusCode switch
        {
            200 => cached.Value != null ? Results.Ok(cached.Value) : Results.Ok(),
            201 => Results.Created(string.Empty, cached.Value),
            202 => Results.Accepted(null, cached.Value),
            204 => Results.NoContent(),
            _ => cached.Value != null
                ? Results.Json(cached.Value, statusCode: cached.StatusCode)
                : Results.StatusCode(cached.StatusCode)
        };
    }

    /// <summary>
    /// Internal class for caching response data.
    /// </summary>
    private sealed class CachedIdempotencyResponse
    {
        public int StatusCode { get; set; } = 200;
        public object? Value { get; set; }
        public string? ResultType { get; set; }
    }
}
