using System.Threading.RateLimiting;

namespace Sprk.Bff.Api.Api.Mcp;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 (#4242; owner decision 2026-12-30; ADR-016, ADR-001).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md). It protects this process's memory from the bodies
// this process's MCP route reads, so it can only run here. No package, no background work, no AI-internal type.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: the "mcp" rate-limit policy (RateLimitingModule), which counts a caller's calls per minute and caps nothing in flight.
//   Extension: not possible there: a rate-limit policy decides when a request starts, when the size of a body sent without Content-Length is
//     not known, and it would hold small calls (tools/list, a widget's polling) behind large ones.
//   Cost of doing nothing: four creates with 30 MB of files at once took DEV from 815 MB to 3,057 MB on an 8 GB instance (2026-12-30).
// =====================================================================================================================

/// <summary>
/// The places for large MCP request bodies in this process: at most <see cref="MaxConcurrent"/> requests hold a body over
/// <see cref="LargeBodyBytes"/> at one time, at most <see cref="MaxWaiting"/> more wait, each for at most <see cref="MaxWait"/>.
/// One instance per process on purpose: what it protects is this process's memory.
/// </summary>
/// <remarks>
/// <para><b>The numbers.</b> Measured on DEV 2026-12-30 (P1v3, 8 GB; projects/spaarkeai-mcp-bff-api-r3/notes/deploy-dev-049.md): about 560 MB of
/// private memory per 30 MB create, and 2.9-3.7 s per call. Two at a time is about 1.1 GB. Eight waiting behind two places is four turns of
/// about 3.7 s, so the last starts within <see cref="MaxWait"/> and still ends well inside the 30 s after which Copilot stops waiting.</para>
/// <para><b>Not covered.</b> What a create does after its call answers: the pre-fill job (capped by <c>ServiceBus:MaxConcurrentCalls</c>) and the
/// commit (reads the staged files one at a time).</para>
/// </remarks>
public sealed class McpLargeBodyGate(TimeProvider time) : IDisposable
{
    /// <summary>A body larger than this needs a place. Every call without files, and a create with up to about 3 MB of files, is under it.</summary>
    public const int LargeBodyBytes = 4 * 1024 * 1024;

    /// <summary>Requests with a large body served at one time.</summary>
    public const int MaxConcurrent = 2;

    /// <summary>Requests with a large body that may wait for a place; the next one is refused at once.</summary>
    public const int MaxWaiting = 8;

    /// <summary>The longest wait for a place; after it the request is refused.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(15);

    private readonly ConcurrencyLimiter _places = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = MaxConcurrent,
        QueueLimit = MaxWaiting,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    });

    /// <summary>Places free now, and requests waiting now.</summary>
    internal (long Free, long Waiting) Snapshot()
    {
        var statistics = _places.GetStatistics()!;
        return (statistics.CurrentAvailablePermits, statistics.CurrentQueuedCount);
    }

    /// <summary>
    /// Takes a place, waiting for one if needed. Throws <see cref="McpLargeBodyRefusedException"/> when too many already wait or
    /// <see cref="MaxWait"/> passes, and <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> is cancelled
    /// (a caller that hung up gives up its turn). Disposing the result frees the place.
    /// </summary>
    internal async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(MaxWait, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        RateLimitLease lease;
        try
        {
            lease = await _places.AcquireAsync(1, either.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new McpLargeBodyRefusedException("wait_expired");
        }

        if (lease.IsAcquired)
        {
            return lease;
        }

        lease.Dispose();
        throw new McpLargeBodyRefusedException("too_many_waiting");
    }

    public void Dispose() => _places.Dispose();
}

/// <summary>No place for a large body; <see cref="Reason"/> is a fixed code for the log. <see cref="McpLargeBodyFilter"/> answers it with 429.</summary>
public sealed class McpLargeBodyRefusedException(string reason) : Exception("No place for a large MCP request body: " + reason)
{
    public string Reason { get; } = reason;
}

/// <summary>
/// Makes a request on an MCP route take a place in <see cref="McpLargeBodyGate"/> once its body passes
/// <see cref="McpLargeBodyGate.LargeBodyBytes"/>, and holds the place until the request ends. No place in time is a 429 ProblemDetails
/// (<see cref="BusyErrorCode"/>) with <c>Retry-After</c>, before any tool runs, so nothing was staged or written and the call can be repeated.
/// </summary>
/// <remarks>
/// <para>The bytes are counted as they are read, not taken from <c>Content-Length</c>, because a client may send none (a chunked body). While
/// a request waits, the rest of its body stays unread, so a waiting request holds little more than <see cref="McpLargeBodyGate.LargeBodyBytes"/>.</para>
/// <para>Chained after authorization, the connector-token check, the Origin check and the per-caller rate limit, none of which reads the
/// body: a caller those refuse never takes a place, and no auth outcome changes.</para>
/// </remarks>
public sealed class McpLargeBodyFilter(McpLargeBodyGate gate, ILogger<McpLargeBodyFilter> logger) : IEndpointFilter
{
    /// <summary>ProblemDetails <c>errorCode</c> of the refusal.</summary>
    public const string BusyErrorCode = "mcp.large_requests_busy";

    private const int RetryAfterSeconds = 10;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var original = http.Request.Body;
        await using var body = new GatedBody(original, gate);
        http.Request.Body = body;
        try
        {
            return await next(context);
        }
        catch (McpLargeBodyRefusedException ex) when (!http.Response.HasStarted)
        {
            logger.LogWarning(
                "[MCP-LARGE-BODY] refused ({Reason}): {MaxConcurrent} large requests in progress. TraceId {TraceId}",
                ex.Reason,
                McpLargeBodyGate.MaxConcurrent,
                http.TraceIdentifier);
            http.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Problem(
                statusCode: StatusCodes.Status429TooManyRequests,
                title: "Too Many Requests",
                detail: "Spaarke is busy with other requests that carry large files. Nothing was saved. Try again in a few seconds.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = BusyErrorCode });
        }
        finally
        {
            http.Request.Body = original;
        }
    }

    /// <summary>The request body, read-only and asynchronous, that takes a place when more than the threshold has been read. Disposing it frees the place.</summary>
    private sealed class GatedBody(Stream inner, McpLargeBodyGate gate) : Stream
    {
        private long _read;
        private IDisposable? _place;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_place is null && _read > McpLargeBodyGate.LargeBodyBytes)
            {
                _place = await gate.EnterAsync(cancellationToken);
            }

            var count = await inner.ReadAsync(buffer, cancellationToken);
            _read += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("The request body is read asynchronously.");

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        // Frees the place only: the server owns the inner stream.
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _place?.Dispose();
                _place = null;
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>Route-builder extension that applies <see cref="McpLargeBodyFilter"/> (the shape of <c>RequireMcpOriginCheck</c>).</summary>
public static class McpLargeBodyFilterExtensions
{
    /// <summary>Limits how many large request bodies the route holds at one time. Chain it AFTER the route's authorization and Origin check.</summary>
    public static TBuilder LimitLargeMcpBodies<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter<TBuilder, McpLargeBodyFilter>();
    }
}
