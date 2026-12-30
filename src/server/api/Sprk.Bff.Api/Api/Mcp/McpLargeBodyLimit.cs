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
/// <para><b>The numbers.</b> Measured on DEV 2026-12-30 (P1v3, 8 GB; #4242): about 560 MB of private memory per 30 MB create, and 2.9-3.7 s per
/// <c>spaarke_create_record</c> call. Six waiting behind two places is three turns of about 3.7 s, so the last one normally starts inside
/// <see cref="MaxWait"/>. A wait and a body read at their longest add up to the 30 s after which Copilot stops waiting.</para>
/// <para><b>What it promises.</b> How many large bodies are held at one time, not a ceiling on the process's memory: the runtime hands freed
/// memory back late (100 minutes after that test about 1 GB was still held). With more than one instance the numbers apply to each.</para>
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
    public const int MaxWaiting = 6;

    /// <summary>The longest wait for a place; after it the request is refused.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(15);

    /// <summary>The longest a request may take to send the rest of its body once it has a place, so a slow sender cannot keep the place.</summary>
    public static readonly TimeSpan MaxBodyRead = TimeSpan.FromSeconds(15);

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
    /// (the server saw the caller hang up). Disposing the result frees the place.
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
            throw new McpLargeBodyRefusedException(McpLargeBodyRefusedException.WaitExpired);
        }

        if (lease.IsAcquired)
        {
            return lease;
        }

        lease.Dispose();
        throw new McpLargeBodyRefusedException(McpLargeBodyRefusedException.TooManyWaiting);
    }

    /// <summary>A source that cancels <see cref="MaxBodyRead"/> from now.</summary>
    internal CancellationTokenSource StartBodyDeadline() => new(MaxBodyRead, time);

    public void Dispose() => _places.Dispose();
}

/// <summary>
/// A large body was refused; <see cref="Reason"/> is one of the codes below. <see cref="McpLargeBodyFilter"/> answers
/// <see cref="UploadTooSlow"/> with 408 and the others with 429.
/// </summary>
public sealed class McpLargeBodyRefusedException(string reason) : Exception("A large MCP request body was refused: " + reason)
{
    internal const string WaitExpired = "wait_expired";
    internal const string TooManyWaiting = "too_many_waiting";
    internal const string UploadTooSlow = "upload_too_slow";

    public string Reason { get; } = reason;
}

/// <summary>
/// Makes a request on an MCP route take a place in <see cref="McpLargeBodyGate"/> once its body passes
/// <see cref="McpLargeBodyGate.LargeBodyBytes"/>, and holds the place until the request ends. No place in time is a 429 ProblemDetails
/// (<see cref="BusyErrorCode"/>) with <c>Retry-After</c>; a body that then takes longer than <see cref="McpLargeBodyGate.MaxBodyRead"/> to arrive
/// is a 408 (<see cref="SlowErrorCode"/>). Both answer before any tool runs, so nothing was staged or written and the call can be repeated.
/// </summary>
/// <remarks>
/// <para>The bytes are counted as they are read, not taken from <c>Content-Length</c>, because a client may send none (a chunked body). While
/// a request waits, the rest of its body stays unread, so a waiting request holds little more than <see cref="McpLargeBodyGate.LargeBodyBytes"/>.</para>
/// <para>Chained after authorization, the connector-token check, the Origin check and the per-caller rate limit, none of which reads the
/// body: a caller those refuse never takes a place, and no auth outcome changes.</para>
/// <para><b>Known limits.</b> (1) A caller that hangs up while it waits usually keeps its turn until <see cref="McpLargeBodyGate.MaxWait"/> or
/// until it gets the place: with over 1 MiB unread Kestrel does not read the connection, so it cannot see the hang-up. Its next reads then
/// fail and free the place. (2) A chunked body over the route's 48 MiB is refused as busy, not 413, when no place is free; one with
/// <c>Content-Length</c> still gets 413 first. (3) After a refusal the server reads the rest of the body for at most 5 s, so a client that
/// needs longer to send it can see a closed connection instead of the answer.</para>
/// </remarks>
public sealed class McpLargeBodyFilter(McpLargeBodyGate gate, ILogger<McpLargeBodyFilter> logger) : IEndpointFilter
{
    /// <summary>ProblemDetails <c>errorCode</c> of the refusal.</summary>
    public const string BusyErrorCode = "mcp.large_requests_busy";

    /// <summary>ProblemDetails <c>errorCode</c> when the body did not arrive in time.</summary>
    public const string SlowErrorCode = "mcp.upload_too_slow";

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
            logger.LogWarning("[MCP-LARGE-BODY] refused ({Reason}). TraceId {TraceId}", ex.Reason, http.TraceIdentifier);
            if (ex.Reason == McpLargeBodyRefusedException.UploadTooSlow)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status408RequestTimeout,
                    title: "Request Timeout",
                    detail: "The files took too long to arrive. Nothing was saved. Try again, or send fewer or smaller files.",
                    extensions: new Dictionary<string, object?> { ["errorCode"] = SlowErrorCode });
            }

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
        private CancellationTokenSource? _bodyDeadline;
        private bool _disposed;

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
                var place = await gate.EnterAsync(cancellationToken);
                if (_disposed)
                {
                    place.Dispose(); // the request ended while it waited; nothing else would free the place
                    ObjectDisposedException.ThrowIf(_disposed, this);
                }

                _place = place;
                _bodyDeadline = gate.StartBodyDeadline();
            }

            var count = _bodyDeadline is null
                ? await inner.ReadAsync(buffer, cancellationToken)
                : await ReadBeforeDeadlineAsync(_bodyDeadline.Token, buffer, cancellationToken);
            _read += count;
            return count;
        }

        private async ValueTask<int> ReadBeforeDeadlineAsync(CancellationToken deadline, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline);
            try
            {
                return await inner.ReadAsync(buffer, either.Token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new McpLargeBodyRefusedException(McpLargeBodyRefusedException.UploadTooSlow);
            }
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
                _disposed = true;
                _bodyDeadline?.Dispose();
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
