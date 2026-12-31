using System.Diagnostics;
using System.Text;
using Azure;
using Azure.AI.DocumentIntelligence;
using Microsoft.Extensions.Options;
using MimeKit;
using MsgReader.Outlook;
using Polly;
using Polly.CircuitBreaker;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Resilience;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Telemetry;
using ResilienceCircuitState = Sprk.Bff.Api.Infrastructure.Resilience.CircuitState;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Service for extracting text from documents.
/// Handles native text formats directly; PDF/DOCX require Document Intelligence (Task 060).
/// Document Intelligence calls are protected by a configurable timeout and Polly circuit breaker.
/// Supports Redis caching of extracted text with ETag-versioned keys (ADR-009).
/// </summary>
public class TextExtractorService : ITextExtractor
{
    private readonly DocumentIntelligenceOptions _options;
    private readonly ILogger<TextExtractorService> _logger;
    private readonly ICircuitBreakerRegistry? _circuitRegistry;
    private readonly ITenantCache _cache;
    private readonly AsyncCircuitBreakerPolicy _docIntelCircuitBreaker;

    // NFR-08 system-level cache allow-listed (FR-05 redis remediation r1):
    // ITextExtractor.ExtractAsync(stream, fileName, driveId, itemId, etag, ct) has no tenantId
    // in scope — the SPE drive+item+etag tuple is already a content-versioned identifier
    // (ETag changes when the file changes, auto-invalidating). Using the "system" sentinel
    // preserves the wrapper invariant while documenting this as a system-level cache exception.
    // On-wire key: spaarke:tenant:system:doc-text:{driveId}:{itemId}:{etag}:v1
    private const string SystemTenantSentinel = "system";
    private const string CacheResource = "doc-text";
    private const int CacheVersion = 1;

    /// <summary>
    /// Cache type identifier for metrics tracking.
    /// </summary>
    private const string CacheType = "text-extraction";

    /// <summary>
    /// Maximum extracted text size to cache (1 MB). Larger results are skipped to avoid
    /// Redis memory pressure. Documents exceeding this threshold are always re-extracted.
    /// </summary>
    private const int MaxCacheableTextBytes = 1_048_576;

    /// <summary>
    /// TTL for cached extracted text. 24 hours balances cache hit rate with freshness.
    /// ETag in the key ensures stale content is never served when documents change.
    /// </summary>
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);

    /// <summary>Managed-identity credential (Program.cs singleton) for the Entra auth path.</summary>
    private readonly Azure.Core.TokenCredential? _managedIdentityCredential;

    /// <summary>1 once the managed-identity notice has been logged (log it once per service instance).</summary>
    private int _managedIdentityAuthLogged;

    /// <summary>
    /// The held Document Intelligence client and the configuration it was built for. The SDK client is
    /// thread-safe and meant to be shared (it owns the HTTP pipeline and caches the managed-identity token),
    /// so one instance serves every extraction instead of one per call. Rebuilt only if the endpoint or key
    /// seen by the options changes.
    /// </summary>
    private sealed record DocIntelClientHolder(string Endpoint, string? Key, DocumentIntelligenceClient Client);

    private DocIntelClientHolder? _docIntelClientHolder;

    /// <summary>First poll interval while a Document Intelligence analysis is young (see <see cref="NextDocIntelPollDelay"/>).</summary>
    internal static readonly TimeSpan DocIntelFastPollInterval = TimeSpan.FromMilliseconds(300);

    /// <summary>How long the short fixed interval is used before the poll loop follows the service's <c>Retry-After</c>.</summary>
    internal static readonly TimeSpan DocIntelFastPollWindow = TimeSpan.FromSeconds(3);

    /// <summary>Interval after the fast window when the service sent no usable <c>Retry-After</c> (the SDK's own default).</summary>
    private static readonly TimeSpan DocIntelFallbackPollInterval = TimeSpan.FromSeconds(1);

    /// <summary>Upper bound on an honoured <c>Retry-After</c>; the overall timeout still ends the wait.</summary>
    private static readonly TimeSpan DocIntelMaxRetryAfter = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Document Intelligence is usable when the endpoint is set AND there is a credential: the API key, or the
    /// injected managed-identity <see cref="Azure.Core.TokenCredential"/> ("key if configured, else MI" — owner
    /// D13, customer-provisioning-orchestration-r1 task 243). Both extraction paths gate on this; before task 243
    /// they required the key, so <see cref="CreateDocIntelClient"/>'s managed-identity branch was unreachable.
    /// </summary>
    private bool IsDocIntelConfigured =>
        !string.IsNullOrWhiteSpace(_options.DocIntelEndpoint)
        && (!string.IsNullOrWhiteSpace(_options.DocIntelKey) || _managedIdentityCredential is not null);

    /// <summary>
    /// A rejected credential (HTTP 401/403, or a managed-identity token that could not be obtained) is a
    /// configuration fault, not a transient one: report it plainly and do not count it toward the circuit
    /// breaker (task 243 — otherwise a keyless environment whose account cannot use Entra would surface as
    /// "temporarily unavailable due to repeated failures").
    /// </summary>
    private static bool IsDocIntelCredentialRejection(Exception ex) =>
        ex is Azure.Identity.AuthenticationFailedException or RequestFailedException { Status: 401 or 403 };

    private const string DocIntelCredentialRejectedMessage =
        "Document Intelligence rejected the service's credential. With managed identity the account needs a " +
        "custom subdomain and the service identity needs the Cognitive Services User role; with an API key, " +
        "the key must be valid for the account.";

    /// <summary>
    /// Builds the Document Intelligence client, selecting Entra (managed identity) when no
    /// <c>DocumentIntelligence:DocIntelKey</c> is configured (auth-v4 task 054 / FR-E5).
    /// </summary>
    /// <remarks>
    /// <b>The Entra path requires a CUSTOM SUBDOMAIN on the Cognitive Services account.</b> An
    /// account reached through a REGIONAL endpoint (<c>https://{region}.api.cognitive.microsoft.com/</c>)
    /// accepts API keys only. Measured 2026-08-22: <c>spaarke-docintel-prod</c> has custom subdomain
    /// <c>spaarke-docintel-prod</c> and CAN use Entra, while <c>spaarke-docintel-dev</c> has
    /// <c>customSubDomainName: null</c> and a regional endpoint, so it CANNOT until a subdomain is
    /// added — an irreversible change that also changes the endpoint URL consumers depend on, hence
    /// escalated rather than applied. The dev UAMI also holds no role on that account yet.
    /// </remarks>
    private DocumentIntelligenceClient CreateDocIntelClient()
    {
        // Callers use GetDocIntelClient(), which builds this once and holds it.
        var endpoint = new Uri(_options.DocIntelEndpoint!);

        if (!string.IsNullOrWhiteSpace(_options.DocIntelKey))
        {
            return new DocumentIntelligenceClient(endpoint, new AzureKeyCredential(_options.DocIntelKey));
        }

        if (_managedIdentityCredential is null)
        {
            throw new InvalidOperationException(
                "DocumentIntelligence:DocIntelKey is not configured and no TokenCredential was supplied, " +
                "so Document Intelligence has no credential. Configure the key, or construct " +
                "TextExtractorService with the DI TokenCredential (ADR-028).");
        }

        if (Interlocked.Exchange(ref _managedIdentityAuthLogged, 1) == 0)
        {
            _logger.LogInformation(
                "DocumentIntelligence auth: Managed Identity (ADR-028). Requires a custom subdomain on " +
                "the account plus a Cognitive Services User role assignment; a regional endpoint will " +
                "reject the token.");
        }
        return new DocumentIntelligenceClient(endpoint, _managedIdentityCredential);
    }

    /// <summary>
    /// Returns the held Document Intelligence client, building it on first use. The credential choice (key if
    /// configured, else managed identity) and the endpoint are exactly those of <see cref="CreateDocIntelClient"/>;
    /// a changed endpoint or key yields a freshly built client. Internal so tests can assert reuse.
    /// </summary>
    internal DocumentIntelligenceClient GetDocIntelClient()
    {
        var endpoint = _options.DocIntelEndpoint!;
        var key = string.IsNullOrWhiteSpace(_options.DocIntelKey) ? null : _options.DocIntelKey;

        while (true)
        {
            var held = Volatile.Read(ref _docIntelClientHolder);
            if (held is not null && held.Endpoint == endpoint && held.Key == key)
            {
                return held.Client;
            }

            // Two racing first calls may each build a client; only the one that publishes is used (a client
            // sends nothing until an operation starts), so every caller ends up on the same holder.
            var created = new DocIntelClientHolder(endpoint, key, CreateDocIntelClient());
            if (ReferenceEquals(Interlocked.CompareExchange(ref _docIntelClientHolder, created, held), held))
            {
                return created.Client;
            }
        }
    }

    /// <summary>
    /// Delay before the next status poll. A short fixed interval while the analysis is young (most extractions
    /// finish inside it, and the SDK's own first wait is a full second); afterwards the service's
    /// <c>Retry-After</c> (whole seconds, capped), else the SDK's one-second default.
    /// </summary>
    /// <param name="waited">Total delay already spent waiting on this analysis.</param>
    /// <param name="retryAfterHeader">The <c>Retry-After</c> value of the latest status response, if any.</param>
    internal static TimeSpan NextDocIntelPollDelay(TimeSpan waited, string? retryAfterHeader)
    {
        if (waited < DocIntelFastPollWindow)
        {
            return DocIntelFastPollInterval;
        }

        if (int.TryParse(retryAfterHeader, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
        {
            var requested = TimeSpan.FromSeconds(seconds);
            return requested < DocIntelMaxRetryAfter ? requested : DocIntelMaxRetryAfter;
        }

        return DocIntelFallbackPollInterval;
    }

    /// <summary>
    /// Waits for a started analysis to finish by polling its status (replaces the SDK's
    /// <c>WaitUntil.Completed</c>, whose fixed first wait and <c>Retry-After</c> handling delayed results the
    /// service already had). Cancellation (caller or the DocIntelTimeoutSeconds token) ends the wait with an
    /// <see cref="OperationCanceledException"/>; a failed analysis surfaces as the same
    /// <see cref="RequestFailedException"/> the SDK wait threw.
    /// </summary>
    /// <param name="operation">An operation started with <c>WaitUntil.Started</c>.</param>
    /// <param name="delay">Wait function; <see cref="Task.Delay(TimeSpan, CancellationToken)"/> when null (tests pass a fake).</param>
    /// <param name="cancellationToken">The linked caller/timeout token.</param>
    internal static async Task<AnalyzeResult> WaitForAnalysisAsync(
        Operation<AnalyzeResult> operation,
        Func<TimeSpan, CancellationToken, Task>? delay,
        CancellationToken cancellationToken)
    {
        delay ??= static (interval, ct) => Task.Delay(interval, ct);

        var waited = TimeSpan.Zero;
        while (!operation.HasCompleted)
        {
            var interval = NextDocIntelPollDelay(waited, ReadRetryAfter(operation));
            await delay(interval, cancellationToken).ConfigureAwait(false);
            waited += interval;
            await operation.UpdateStatusAsync(cancellationToken).ConfigureAwait(false);
        }

        // Throws the analysis's RequestFailedException when it ended in failure.
        return operation.Value;
    }

    private static string? ReadRetryAfter(Operation<AnalyzeResult> operation) =>
        operation.GetRawResponse().Headers.TryGetValue("Retry-After", out var value) ? value : null;

    public TextExtractorService(
        IOptions<DocumentIntelligenceOptions> options,
        ILogger<TextExtractorService> logger,
        ITenantCache cache,
        ICircuitBreakerRegistry? circuitRegistry = null,
        Azure.Core.TokenCredential? managedIdentityCredential = null)
    {
        _options = options.Value;
        _logger = logger;
        _circuitRegistry = circuitRegistry;
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _managedIdentityCredential = managedIdentityCredential;

        // Register circuit breaker for Document Intelligence
        _circuitRegistry?.RegisterCircuit(CircuitBreakerRegistry.DocumentIntelligence);

        // Build Polly circuit breaker: opens after N consecutive failures, breaks for M seconds
        _docIntelCircuitBreaker = Policy
            .Handle<Exception>()
            .CircuitBreakerAsync(
                exceptionsAllowedBeforeBreaking: _options.DocIntelCircuitBreakerThreshold,
                durationOfBreak: TimeSpan.FromSeconds(_options.DocIntelCircuitBreakerBreakSeconds),
                onBreak: (exception, duration) =>
                {
                    _logger.LogError(
                        "Document Intelligence circuit breaker OPENED after {Threshold} consecutive failures. Breaking for {Duration}s. Last error: {Error}",
                        _options.DocIntelCircuitBreakerThreshold,
                        duration.TotalSeconds,
                        exception.Message);
                    _circuitRegistry?.RecordStateChange(
                        CircuitBreakerRegistry.DocumentIntelligence,
                        ResilienceCircuitState.Open,
                        duration);
                },
                onReset: () =>
                {
                    _logger.LogInformation("Document Intelligence circuit breaker RESET - service recovered");
                    _circuitRegistry?.RecordStateChange(
                        CircuitBreakerRegistry.DocumentIntelligence,
                        ResilienceCircuitState.Closed);
                },
                onHalfOpen: () =>
                {
                    _logger.LogInformation("Document Intelligence circuit breaker HALF-OPEN - testing availability");
                    _circuitRegistry?.RecordStateChange(
                        CircuitBreakerRegistry.DocumentIntelligence,
                        ResilienceCircuitState.HalfOpen);
                });
    }

    /// <summary>
    /// Extract text from a file stream.
    /// </summary>
    /// <param name="fileStream">The file content stream.</param>
    /// <param name="fileName">The file name (used to determine extraction method).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Extraction result with text or error message.</returns>
    public async Task<TextExtractionResult> ExtractAsync(
        Stream fileStream,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        var extension = Path.GetExtension(fileName)?.ToLowerInvariant() ?? string.Empty;

        _logger.LogDebug("Extracting text from a {FileExtension} file", FileKind(fileName));

        // Check if file type is supported
        if (!_options.SupportedFileTypes.TryGetValue(extension, out var fileTypeConfig))
        {
            _logger.LogWarning("File type {FileExtension} is not supported", FileKind(fileName));
            // The result's message reaches callers' logs too, so it names the type the same way.
            return TextExtractionResult.NotSupported(FileKind(fileName));
        }

        // Check if file type is enabled. The extension is a configured key here, never free text.
        if (!fileTypeConfig.Enabled)
        {
            _logger.LogWarning("File type {FileExtension} is disabled", extension);
            return TextExtractionResult.Disabled(extension);
        }

        // Route to appropriate extraction method
        return fileTypeConfig.Method switch
        {
            ExtractionMethod.Native => await ExtractNativeAsync(fileStream, fileName, cancellationToken),
            ExtractionMethod.DocumentIntelligence => await ExtractViaDocIntelAsync(fileStream, fileName, cancellationToken),
            ExtractionMethod.VisionOcr => HandleVisionOcrFile(fileName),
            ExtractionMethod.Email => await ExtractEmailAsync(fileStream, fileName, cancellationToken),
            _ => TextExtractionResult.NotSupported(extension)
        };
    }

    /// <summary>
    /// Extract text from a file stream with Redis cache support (ADR-009).
    /// When driveId, itemId, and etag are provided, extracted text is cached in Redis
    /// with key <c>sdap:ai:text:{driveId}:{itemId}:v{etag}</c> and 24-hour TTL.
    /// Cache hit skips extraction entirely. ETag in key ensures auto-invalidation on document change.
    /// </summary>
    public async Task<TextExtractionResult> ExtractAsync(
        Stream fileStream,
        string fileName,
        string? driveId,
        string? itemId,
        string? etag,
        CancellationToken cancellationToken = default)
    {
        // If cache identifiers are incomplete, fall back to non-cached extraction.
        // FR-05 redis remediation r1: nullable IDistributedCache fallback removed — the symmetric
        // CacheModule registration guarantees ITenantCache is always present.
        if (string.IsNullOrEmpty(driveId) || string.IsNullOrEmpty(itemId) || string.IsNullOrEmpty(etag))
        {
            _logger.LogDebug(
                "Cache identifiers incomplete, extracting without cache (DriveId={DriveId}, ItemId={ItemId}, HasETag={HasETag})",
                driveId ?? "(null)", itemId ?? "(null)", !string.IsNullOrEmpty(etag));
            return await ExtractAsync(fileStream, fileName, cancellationToken);
        }

        // Sanitize ETag (remove surrounding quotes if present, common in HTTP headers)
        var sanitizedEtag = etag.Trim('"');
        var cacheId = $"{driveId}:{itemId}:{sanitizedEtag}";

        // Try cache lookup first (cache-aside pattern per ADR-009)
        var cachedResult = await TryGetFromCacheAsync(cacheId, cancellationToken);
        if (cachedResult != null)
        {
            return cachedResult;
        }

        // Cache miss — perform extraction
        var result = await ExtractAsync(fileStream, fileName, cancellationToken);

        // Cache successful results (skip failures, vision-required, and oversized text)
        if (result.Success && result.Text != null && !result.IsVisionRequired)
        {
            await TrySetInCacheAsync(cacheId, result, cancellationToken);
        }

        return result;
    }

    /// <summary>
    /// Try to retrieve cached extraction result from Redis.
    /// Returns null on cache miss or error (graceful degradation).
    /// </summary>
    private async Task<TextExtractionResult?> TryGetFromCacheAsync(
        string cacheId,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // NFR-08 system-level allow-listed: tenant scope = "system" (see class header).
            var cachedText = await _cache.GetAsync<string>(
                SystemTenantSentinel, CacheResource, cacheId, CacheVersion, ct: cancellationToken);
            sw.Stop();

            if (cachedText != null)
            {
                _logger.LogDebug(
                    "Text extraction cache HIT for id {CacheId} ({CharCount} chars, {LatencyMs:F1}ms)",
                    cacheId, cachedText.Length, sw.Elapsed.TotalMilliseconds);
                CacheMetrics.RecordHit(sw.Elapsed.TotalMilliseconds, CacheType);

                // Reconstruct a successful result from cached text.
                // We don't cache EmailMetadata — email extraction is fast and metadata is rarely reused.
                return TextExtractionResult.Succeeded(cachedText, TextExtractionMethod.Native);
            }

            _logger.LogDebug(
                "Text extraction cache MISS for id {CacheId} ({LatencyMs:F1}ms)",
                cacheId, sw.Elapsed.TotalMilliseconds);
            CacheMetrics.RecordMiss(sw.Elapsed.TotalMilliseconds, CacheType);
            return null;
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogWarning(ex,
                "Error reading text extraction cache for id {CacheId}, proceeding with extraction",
                cacheId);
            CacheMetrics.RecordMiss(sw.Elapsed.TotalMilliseconds, CacheType);
            return null; // Graceful degradation — cache failure should not block extraction
        }
    }

    /// <summary>
    /// Try to store extraction result in Redis cache.
    /// Skips documents with extracted text exceeding 1 MB to avoid Redis memory pressure.
    /// Errors are logged but do not propagate (caching is optimization, not requirement).
    /// </summary>
    private async Task TrySetInCacheAsync(
        string cacheId,
        TextExtractionResult result,
        CancellationToken cancellationToken)
    {
        if (result.Text == null) return;

        // Skip caching for large documents (> 1 MB) to avoid Redis memory pressure
        var textByteSize = Encoding.UTF8.GetByteCount(result.Text);
        if (textByteSize > MaxCacheableTextBytes)
        {
            _logger.LogDebug(
                "Skipping cache for id {CacheId}: text size {SizeKB:F0}KB exceeds {MaxKB}KB limit",
                cacheId, textByteSize / 1024.0, MaxCacheableTextBytes / 1024);
            return;
        }

        try
        {
            // NFR-08 system-level allow-listed: tenant scope = "system" (see class header).
            await _cache.SetAsync(
                SystemTenantSentinel, CacheResource, cacheId, CacheVersion,
                result.Text, CacheTtl, ct: cancellationToken);

            _logger.LogDebug(
                "Cached extracted text for id {CacheId} ({CharCount} chars, {SizeKB:F0}KB, TTL={TtlHours}h)",
                cacheId, result.Text.Length, textByteSize / 1024.0, CacheTtl.TotalHours);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Error caching extracted text for id {CacheId}, extraction result still returned",
                cacheId);
            // Don't throw — caching is optimization, not requirement
        }
    }

    /// <summary>
    /// Handle image files that require vision model processing.
    /// Returns a special result indicating the file should be processed directly by vision model.
    /// </summary>
    private TextExtractionResult HandleVisionOcrFile(string fileName)
    {
        // Check if vision model is configured
        if (string.IsNullOrEmpty(_options.ImageSummarizeModel))
        {
            _logger.LogWarning(
                "Vision model not configured. Cannot process an image file ({FileExtension}). " +
                "Set Ai:ImageSummarizeModel in configuration.",
                FileKind(fileName));
            return TextExtractionResult.Failed(
                "Vision model is not configured. Image summarization is unavailable.",
                TextExtractionMethod.VisionOcr);
        }

        _logger.LogDebug(
            "An image file ({FileExtension}) will be processed by vision model {Model}",
            FileKind(fileName), _options.ImageSummarizeModel);

        // Return special result indicating vision processing is required
        return TextExtractionResult.RequiresVision();
    }

    /// <summary>
    /// Extract text from email files (.eml and .msg formats).
    /// Uses MimeKit for .eml (MIME) and MsgReader for .msg (Outlook) formats.
    /// Returns both formatted text for AI and structured metadata for Dataverse.
    /// </summary>
    private async Task<TextExtractionResult> ExtractEmailAsync(
        Stream fileStream,
        string fileName,
        CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(fileName)?.ToLowerInvariant() ?? string.Empty;

        try
        {
            // MsgReader needs a stream that can seek; one read from storage cannot. An .eml is read as it comes.
            using var buffered = extension == ".msg" && !fileStream.CanSeek ? new MemoryStream() : null;
            if (buffered is not null)
            {
                // A download has no length to check first, so the size limit is checked while it is read.
                var chunk = new byte[81920];
                int read;
                while ((read = await fileStream.ReadAsync(chunk, cancellationToken)) > 0)
                {
                    if (buffered.Length + read > _options.MaxFileSizeBytes)
                    {
                        return TextExtractionResult.Failed(
                            $"File size exceeds maximum allowed ({_options.MaxFileSizeBytes / (1024.0 * 1024.0):F1}MB).",
                            TextExtractionMethod.Email);
                    }

                    buffered.Write(chunk, 0, read);
                }

                buffered.Position = 0;
                fileStream = buffered;
            }

            // Check file size
            if (fileStream.CanSeek && fileStream.Length > _options.MaxFileSizeBytes)
            {
                var sizeMb = fileStream.Length / (1024.0 * 1024.0);
                var maxMb = _options.MaxFileSizeBytes / (1024.0 * 1024.0);
                return TextExtractionResult.Failed(
                    $"File size ({sizeMb:F1}MB) exceeds maximum allowed ({maxMb:F1}MB).",
                    TextExtractionMethod.Email);
            }

            string text;
            EmailMetadata metadata;

            if (extension == ".eml")
            {
                (text, metadata) = await ExtractFromEmlAsync(fileStream, cancellationToken);
            }
            else if (extension == ".msg")
            {
                (text, metadata) = ExtractFromMsg(fileStream);
            }
            else
            {
                return TextExtractionResult.Failed(
                    $"Unsupported email format: {extension}",
                    TextExtractionMethod.Email);
            }

            // Check for empty content
            if (string.IsNullOrWhiteSpace(text))
            {
                return TextExtractionResult.Failed(
                    "Email is empty or contains no readable text.",
                    TextExtractionMethod.Email);
            }

            // Check estimated token count against limit
            var estimatedTokens = text.Length / 4;
            if (estimatedTokens > _options.MaxInputTokens)
            {
                _logger.LogWarning(
                    "An email ({FileExtension}) has ~{EstimatedTokens} tokens, exceeding limit of {MaxTokens}. Text will be truncated.",
                    FileKind(fileName), estimatedTokens, _options.MaxInputTokens);

                var maxChars = _options.MaxInputTokens * 4;
                text = text[..Math.Min(text.Length, maxChars)];
                text += "\n\n[Content truncated due to size limits]";
            }

            // Truncate email body in metadata if needed (max 10K chars for Dataverse field)
            const int maxBodyChars = 10000;
            if (metadata.Body?.Length > maxBodyChars)
            {
                metadata.Body = metadata.Body[..maxBodyChars] + "\n\n[Content truncated]";
            }

            _logger.LogDebug(
                "Successfully extracted {CharCount} characters from an email ({FileExtension}, {AttachmentCount} attachments)",
                text.Length, FileKind(fileName), metadata.Attachments.Count);

            return TextExtractionResult.SucceededWithEmail(text, metadata);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to extract text from an email ({FileExtension})", FileKind(fileName));
            return TextExtractionResult.Failed(
                $"Failed to extract email content: {ex.Message}",
                TextExtractionMethod.Email);
        }
    }

    /// <summary>
    /// Extract text and metadata from .eml (MIME) email file using MimeKit.
    /// </summary>
    private static async Task<(string Text, EmailMetadata Metadata)> ExtractFromEmlAsync(
        Stream fileStream,
        CancellationToken cancellationToken)
    {
        var message = await MimeMessage.LoadAsync(Email.EmailParsing.MimeOptions, fileStream, cancellationToken);

        var body = message.TextBody ?? StripHtml(message.HtmlBody);

        // Extract attachments
        var attachments = new List<EmailAttachment>();
        foreach (var attachment in message.Attachments)
        {
            var mimeAttachment = attachment as MimePart;
            if (mimeAttachment != null)
            {
                attachments.Add(new EmailAttachment
                {
                    Filename = mimeAttachment.FileName ?? "unnamed",
                    MimeType = mimeAttachment.ContentType?.MimeType,
                    ContentId = mimeAttachment.ContentId,
                    IsInline = mimeAttachment.ContentDisposition?.Disposition == ContentDisposition.Inline
                });
            }
        }

        // Also check body parts for inline attachments
        if (message.Body is Multipart multipart)
        {
            ExtractAttachmentsFromMultipart(multipart, attachments);
        }

        var metadata = new EmailMetadata
        {
            Subject = message.Subject,
            From = message.From?.ToString(),
            To = message.To?.ToString(),
            Cc = message.Cc?.ToString(),
            Date = message.Date.LocalDateTime,
            Body = body,
            Attachments = attachments.DistinctBy(a => a.Filename).ToList()
        };

        var text = FormatEmailContent(
            metadata.Subject, metadata.From, metadata.To, metadata.Cc, metadata.Date, body);
        var unreadParts = Email.EmailParsing.CountUnreadParts(message);
        if (unreadParts > 0)
        {
            text += $"\n\n[{unreadParts} deeply nested parts of this email were not read]";
        }

        return (text, metadata);
    }

    /// <summary>
    /// Recursively extract attachments from multipart MIME structure.
    /// </summary>
    private static void ExtractAttachmentsFromMultipart(Multipart multipart, List<EmailAttachment> attachments)
    {
        foreach (var part in multipart)
        {
            if (part is Multipart nested)
            {
                ExtractAttachmentsFromMultipart(nested, attachments);
            }
            else if (part is MimePart mimePart)
            {
                // Skip text/plain and text/html body parts
                if (mimePart.ContentType.MimeType == "text/plain" ||
                    mimePart.ContentType.MimeType == "text/html")
                {
                    if (mimePart.ContentDisposition?.Disposition != ContentDisposition.Attachment)
                        continue;
                }

                var attachment = new EmailAttachment
                {
                    Filename = mimePart.FileName ?? mimePart.ContentId ?? "unnamed",
                    MimeType = mimePart.ContentType?.MimeType,
                    ContentId = mimePart.ContentId,
                    IsInline = mimePart.ContentDisposition?.Disposition == ContentDisposition.Inline,
                    SizeBytes = 0 // Size unknown at extraction time
                };

                attachments.Add(attachment);
            }
        }
    }

    /// <summary>
    /// Extract text and metadata from .msg (Outlook) email file using MsgReader.
    /// </summary>
    private static (string Text, EmailMetadata Metadata) ExtractFromMsg(Stream fileStream)
    {
        using var msg = new Storage.Message(fileStream);

        var body = msg.BodyText ?? StripHtml(msg.BodyHtml);

        // Extract attachments from MSG
        var attachments = new List<EmailAttachment>();
        if (msg.Attachments != null)
        {
            foreach (var attachment in msg.Attachments)
            {
                if (attachment is Storage.Attachment msgAttachment)
                {
                    attachments.Add(new EmailAttachment
                    {
                        Filename = msgAttachment.FileName ?? "unnamed",
                        MimeType = msgAttachment.MimeType,
                        SizeBytes = msgAttachment.Data?.Length ?? 0,
                        ContentId = msgAttachment.ContentId,
                        IsInline = msgAttachment.IsInline
                    });
                }
                else if (attachment is Storage.Message embeddedMsg)
                {
                    // Embedded email as attachment
                    attachments.Add(new EmailAttachment
                    {
                        Filename = embeddedMsg.Subject ?? "embedded-email.msg",
                        MimeType = "message/rfc822",
                        IsInline = false
                    });
                }
            }
        }

        var metadata = new EmailMetadata
        {
            Subject = msg.Subject,
            From = msg.Sender?.Email ?? msg.Sender?.DisplayName,
            To = RecipientsOf(msg, RecipientType.To),
            Cc = RecipientsOf(msg, RecipientType.Cc),
            Date = msg.SentOn?.DateTime, // MsgReader 6.x returns DateTimeOffset?
            Body = body,
            Attachments = attachments
        };

        var text = FormatEmailContent(
            metadata.Subject, metadata.From, metadata.To, metadata.Cc, metadata.Date, body);

        return (text, metadata);
    }

    /// <summary>The recipients of one kind, as an .eml gives them in To and Cc; null when there are none.</summary>
    private static string? RecipientsOf(Storage.Message msg, RecipientType type)
    {
        var addresses = (msg.Recipients ?? [])
            .Where(r => r.Type == type)
            .Select(r => string.IsNullOrEmpty(r.Email) ? r.DisplayName : r.Email)
            .Where(s => !string.IsNullOrEmpty(s));
        var recipients = string.Join(", ", addresses);
        return recipients.Length == 0 ? null : recipients;
    }

    /// <summary>
    /// Format email content into structured text for AI analysis.
    /// </summary>
    private static string FormatEmailContent(
        string? subject,
        string? from,
        string? to,
        string? cc,
        DateTime? date,
        string? body)
    {
        var sb = new StringBuilder();

        sb.AppendLine("=== EMAIL MESSAGE ===");
        sb.AppendLine();

        if (!string.IsNullOrEmpty(subject))
            sb.AppendLine($"Subject: {subject}");

        if (!string.IsNullOrEmpty(from))
            sb.AppendLine($"From: {from}");

        if (!string.IsNullOrEmpty(to))
            sb.AppendLine($"To: {to}");

        if (!string.IsNullOrEmpty(cc))
            sb.AppendLine($"CC: {cc}");

        if (date.HasValue)
            sb.AppendLine($"Date: {date.Value:yyyy-MM-dd HH:mm}");

        sb.AppendLine();
        sb.AppendLine("=== EMAIL BODY ===");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(body))
        {
            sb.Append(body.Trim());
        }
        else
        {
            sb.AppendLine("[No body content]");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Strip HTML tags from content to extract plain text.
    /// Simple implementation for email HTML bodies.
    /// </summary>
    private static string? StripHtml(string? html)
    {
        if (string.IsNullOrEmpty(html)) return null;

        // Remove script and style blocks
        var text = Email.EmailParsing.ReplaceHiddenBlocks(html, "");

        // Replace <br>, <p>, <div> with newlines
        text = System.Text.RegularExpressions.Regex.Replace(text, @"<br\s*/?>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        text = Email.EmailParsing.ReplaceTags(text, "\n", "p", "div");

        // Remove remaining HTML tags
        text = Email.EmailParsing.ReplaceTags(text, "");

        // Decode HTML entities
        text = System.Net.WebUtility.HtmlDecode(text);

        // Clean up excessive whitespace
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\n{3,}", "\n\n");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"[ \t]+", " ");

        return text.Trim();
    }

    /// <summary>
    /// Extract text from native text files (TXT, MD, JSON, CSV, XML, HTML).
    /// Uses encoding detection to handle UTF-8, UTF-16 with BOM.
    /// </summary>
    private async Task<TextExtractionResult> ExtractNativeAsync(
        Stream fileStream,
        string fileName,
        CancellationToken cancellationToken)
    {
        try
        {
            // Check file size
            if (fileStream.CanSeek && fileStream.Length > _options.MaxFileSizeBytes)
            {
                var sizeMb = fileStream.Length / (1024.0 * 1024.0);
                var maxMb = _options.MaxFileSizeBytes / (1024.0 * 1024.0);
                return TextExtractionResult.Failed(
                    $"File size ({sizeMb:F1}MB) exceeds maximum allowed ({maxMb:F1}MB).",
                    TextExtractionMethod.Native);
            }

            // Read with encoding detection (handles BOM for UTF-8, UTF-16 LE/BE)
            using var reader = new StreamReader(
                fileStream,
                encoding: Encoding.UTF8, // Default fallback
                detectEncodingFromByteOrderMarks: true,
                bufferSize: 4096,
                leaveOpen: true);

            var text = await reader.ReadToEndAsync(cancellationToken);

            // Check for empty content
            if (string.IsNullOrWhiteSpace(text))
            {
                return TextExtractionResult.Failed(
                    "File is empty or contains only whitespace.",
                    TextExtractionMethod.Native);
            }

            // Check estimated token count against limit
            var estimatedTokens = text.Length / 4;
            if (estimatedTokens > _options.MaxInputTokens)
            {
                _logger.LogWarning(
                    "A {FileExtension} file has ~{EstimatedTokens} tokens, exceeding limit of {MaxTokens}. Text will be truncated.",
                    FileKind(fileName), estimatedTokens, _options.MaxInputTokens);

                // Truncate to approximately MaxInputTokens
                var maxChars = _options.MaxInputTokens * 4;
                text = text[..Math.Min(text.Length, maxChars)];
                text += "\n\n[Content truncated due to size limits]";
            }

            _logger.LogDebug(
                "Successfully extracted {CharCount} characters from a {FileExtension} file",
                text.Length, FileKind(fileName));

            return TextExtractionResult.Succeeded(text, TextExtractionMethod.Native);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to extract text from a {FileExtension} file", FileKind(fileName));
            return TextExtractionResult.Failed(
                $"Failed to extract text: {ex.Message}",
                TextExtractionMethod.Native);
        }
    }

    /// <summary>
    /// Extract text from PDF/DOCX files using Azure Document Intelligence.
    /// Uses the prebuilt-read model for general document text extraction.
    /// Protected by a configurable timeout (default 30s) and Polly circuit breaker.
    /// </summary>
    private async Task<TextExtractionResult> ExtractViaDocIntelAsync(
        Stream fileStream,
        string fileName,
        CancellationToken cancellationToken)
    {
        // Check if Document Intelligence is configured (endpoint + key OR managed identity — task 243)
        if (!IsDocIntelConfigured)
        {
            _logger.LogWarning(
                "Document Intelligence not configured. Cannot extract text from a {FileExtension} file. " +
                "Set DocumentIntelligence:DocIntelEndpoint, plus DocumentIntelligence:DocIntelKey or a managed identity.",
                FileKind(fileName));
            return TextExtractionResult.Failed(
                "Document Intelligence is not configured. PDF/DOCX extraction is unavailable.",
                TextExtractionMethod.DocumentIntelligence);
        }

        // Check circuit breaker state before making the call
        if (_docIntelCircuitBreaker.CircuitState == Polly.CircuitBreaker.CircuitState.Open)
        {
            _logger.LogWarning(
                "Document Intelligence circuit breaker is OPEN. Skipping extraction for a {FileExtension} file",
                FileKind(fileName));
            return TextExtractionResult.Failed(
                "Document text extraction is temporarily unavailable due to repeated service failures. Please try again in a few minutes.",
                TextExtractionMethod.DocumentIntelligence);
        }

        try
        {
            // Execute within circuit breaker policy
            return await _docIntelCircuitBreaker.ExecuteAsync(async (ct) =>
            {
                return await ExtractViaDocIntelCoreAsync(fileStream, fileName, ct);
            }, cancellationToken);
        }
        catch (BrokenCircuitException)
        {
            _logger.LogWarning(
                "Document Intelligence circuit breaker rejected request for a {FileExtension} file",
                FileKind(fileName));
            return TextExtractionResult.Failed(
                "Document text extraction is temporarily unavailable due to repeated service failures. Please try again in a few minutes.",
                TextExtractionMethod.DocumentIntelligence);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Timeout from linked token, not user cancellation
            _logger.LogWarning(
                "Document Intelligence extraction timed out after {Timeout}s for a {FileExtension} file",
                _options.DocIntelTimeoutSeconds, FileKind(fileName));
            _circuitRegistry?.RecordFailure(CircuitBreakerRegistry.DocumentIntelligence);
            return TextExtractionResult.Failed(
                $"Document text extraction took too long (exceeded {_options.DocIntelTimeoutSeconds}s timeout). The document may be very large or complex. Please try again later.",
                TextExtractionMethod.DocumentIntelligence);
        }
    }

    /// <summary>
    /// Core Document Intelligence extraction logic, called within circuit breaker and timeout protection.
    /// </summary>
    private async Task<TextExtractionResult> ExtractViaDocIntelCoreAsync(
        Stream fileStream,
        string fileName,
        CancellationToken cancellationToken)
    {
        try
        {
            // Check file size before processing
            if (fileStream.CanSeek && fileStream.Length > _options.MaxFileSizeBytes)
            {
                var sizeMb = fileStream.Length / (1024.0 * 1024.0);
                var maxMb = _options.MaxFileSizeBytes / (1024.0 * 1024.0);
                return TextExtractionResult.Failed(
                    $"File size ({sizeMb:F1}MB) exceeds maximum allowed ({maxMb:F1}MB).",
                    TextExtractionMethod.DocumentIntelligence);
            }

            _logger.LogDebug(
                "Starting Document Intelligence extraction for a {FileExtension} file (timeout: {Timeout}s)",
                FileKind(fileName), _options.DocIntelTimeoutSeconds);

            // Held client (auth-v4 task 054: key-or-managed-identity, see CreateDocIntelClient / GetDocIntelClient)
            var client = GetDocIntelClient();

            // Read stream to BinaryData (required by SDK)
            using var memoryStream = new MemoryStream();
            await fileStream.CopyToAsync(memoryStream, cancellationToken);
            var binaryData = BinaryData.FromBytes(memoryStream.ToArray());

            // Create linked CancellationToken with configurable timeout
            using var timeoutCts = new CancellationTokenSource(
                TimeSpan.FromSeconds(_options.DocIntelTimeoutSeconds));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, timeoutCts.Token);

            // Analyze document using prebuilt-read model with timeout-protected token
            var operation = await client.AnalyzeDocumentAsync(
                WaitUntil.Started,
                "prebuilt-read",
                binaryData,
                cancellationToken: linkedCts.Token);

            var result = await WaitForAnalysisAsync(operation, delay: null, linkedCts.Token);

            // Record success with circuit breaker registry
            _circuitRegistry?.RecordSuccess(CircuitBreakerRegistry.DocumentIntelligence);

            // Extract text - prefer Content (for native DOCX/digital PDFs) over Pages/Lines (for scanned docs)
            string text;
            if (!string.IsNullOrWhiteSpace(result.Content))
            {
                // Native digital documents (DOCX, digital PDFs) have text in Content property
                text = result.Content.Trim();
                _logger.LogDebug(
                    "Extracted {CharCount} chars from a {FileExtension} file using Content property",
                    text.Length, FileKind(fileName));
            }
            else
            {
                // Scanned documents have OCR text in Pages/Lines
                var textBuilder = new StringBuilder();
                foreach (var page in result.Pages)
                {
                    foreach (var line in page.Lines)
                    {
                        textBuilder.AppendLine(line.Content);
                    }
                    // Add page break between pages
                    if (result.Pages.Count > 1)
                    {
                        textBuilder.AppendLine();
                    }
                }
                text = textBuilder.ToString().Trim();
                _logger.LogDebug(
                    "Extracted {CharCount} chars from a {FileExtension} file using Pages/Lines ({PageCount} pages)",
                    text.Length, FileKind(fileName), result.Pages.Count);
            }

            // Check for empty content
            if (string.IsNullOrWhiteSpace(text))
            {
                _logger.LogWarning("Document Intelligence returned no text for a {FileExtension} file", FileKind(fileName));
                return TextExtractionResult.Failed(
                    "No text could be extracted from the document. The file may be empty, image-only, or corrupted.",
                    TextExtractionMethod.DocumentIntelligence);
            }

            // Check estimated token count against limit
            var estimatedTokens = text.Length / 4;
            if (estimatedTokens > _options.MaxInputTokens)
            {
                _logger.LogWarning(
                    "A {FileExtension} file has ~{EstimatedTokens} tokens, exceeding limit of {MaxTokens}. Text will be truncated.",
                    FileKind(fileName), estimatedTokens, _options.MaxInputTokens);

                var maxChars = _options.MaxInputTokens * 4;
                text = text[..Math.Min(text.Length, maxChars)];
                text += "\n\n[Content truncated due to size limits]";
            }

            _logger.LogInformation(
                "Successfully extracted {CharCount} characters from a {FileExtension} file using Document Intelligence ({PageCount} pages)",
                text.Length, FileKind(fileName), result.Pages.Count);

            // Preserve the page structure the SDK returns (task 041 / FR-13): a parallel per-page
            // representation the attachment-grounded action extractor uses to CODE-DERIVE a machine-verified
            // page locator. Built from Pages/Lines regardless of which branch produced `text` above, so it is
            // available for both native-digital (Content) and scanned (OCR) documents. Additive — `text`
            // (the flat representation existing callers read) is unchanged.
            var pages = result.Pages
                .Select((page, i) => new ExtractedPage(
                    page.PageNumber > 0 ? page.PageNumber : i + 1,
                    string.Join("\n", page.Lines.Select(l => l.Content))))
                .ToList();

            return TextExtractionResult.Succeeded(text, TextExtractionMethod.DocumentIntelligence)
                with
            { Pages = pages };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Timeout from the linked token — rethrow so outer handler catches it
            _logger.LogWarning(
                "Document Intelligence extraction timed out after {Timeout}s for a {FileExtension} file",
                _options.DocIntelTimeoutSeconds, FileKind(fileName));
            _circuitRegistry?.RecordFailure(CircuitBreakerRegistry.DocumentIntelligence);
            throw;
        }
        catch (RequestFailedException ex) when (ex.Status == 400)
        {
            // 400 errors are client-side (bad document) — don't count toward circuit breaker
            _logger.LogWarning(ex, "Document Intelligence could not process a {FileExtension} file - invalid or unsupported format", FileKind(fileName));
            return TextExtractionResult.Failed(
                "The document format is invalid or unsupported by Document Intelligence.",
                TextExtractionMethod.DocumentIntelligence);
        }
        catch (Exception ex) when (IsDocIntelCredentialRejection(ex))
        {
            _logger.LogError(ex, "Document Intelligence rejected the credential for a {FileExtension} file", FileKind(fileName));
            return TextExtractionResult.Failed(DocIntelCredentialRejectedMessage, TextExtractionMethod.DocumentIntelligence);
        }
        catch (RequestFailedException ex)
        {
            _logger.LogError(ex, "Document Intelligence API error for a {FileExtension} file: {Status} {Code}",
                FileKind(fileName), ex.Status, ex.ErrorCode);
            _circuitRegistry?.RecordFailure(CircuitBreakerRegistry.DocumentIntelligence);
            // Rethrow so circuit breaker tracks it
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to extract text from a {FileExtension} file using Document Intelligence", FileKind(fileName));
            _circuitRegistry?.RecordFailure(CircuitBreakerRegistry.DocumentIntelligence);
            // Rethrow so circuit breaker tracks it
            throw;
        }
    }

    /// <summary>
    /// Task 040 (spaarkeai-compose-r6, FR-06): STRUCTURED layout extraction — the structured twin of
    /// <see cref="ExtractViaDocIntelAsync"/>. Calls Azure Document Intelligence <c>prebuilt-layout</c>
    /// (the model <see cref="SemanticDocumentChunker"/> already documents as the layout source) and maps
    /// the result to the neutral <see cref="Sprk.Bff.Api.Services.Ai.PublicContracts.DocumentLayout"/>
    /// contract: paragraphs-with-roles + tables interleaved in span order, with table-cell paragraphs
    /// deduplicated into their table (the layout model reports cell content BOTH as paragraphs and as
    /// table cells). Shares the flat-text path's configuration, size limit, timeout, and circuit
    /// breaker; never throws — failures return <see cref="LayoutExtractionResult.Failed"/>.
    /// </summary>
    public async Task<LayoutExtractionResult> ExtractLayoutAsync(
        Stream fileStream,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        if (!IsDocIntelConfigured)
        {
            _logger.LogWarning(
                "Document Intelligence not configured. Cannot extract layout from a {FileExtension} file. " +
                "Set DocumentIntelligence:DocIntelEndpoint, plus DocumentIntelligence:DocIntelKey or a managed identity.",
                FileKind(fileName));
            return LayoutExtractionResult.Failed(
                "Document Intelligence is not configured. Structured layout extraction is unavailable.");
        }

        if (_docIntelCircuitBreaker.CircuitState == Polly.CircuitBreaker.CircuitState.Open)
        {
            _logger.LogWarning(
                "Document Intelligence circuit breaker is OPEN. Skipping layout extraction for a {FileExtension} file",
                FileKind(fileName));
            return LayoutExtractionResult.Failed(
                "Document layout extraction is temporarily unavailable due to repeated service failures. Please try again in a few minutes.");
        }

        if (fileStream.CanSeek && fileStream.Length > _options.MaxFileSizeBytes)
        {
            var sizeMb = fileStream.Length / (1024.0 * 1024.0);
            var maxMb = _options.MaxFileSizeBytes / (1024.0 * 1024.0);
            return LayoutExtractionResult.Failed(
                $"File size ({sizeMb:F1}MB) exceeds maximum allowed ({maxMb:F1}MB).");
        }

        try
        {
            return await _docIntelCircuitBreaker.ExecuteAsync(
                async ct => await ExtractLayoutCoreAsync(fileStream, fileName, ct),
                cancellationToken);
        }
        catch (BrokenCircuitException)
        {
            _logger.LogWarning(
                "Document Intelligence circuit breaker rejected layout request for a {FileExtension} file", FileKind(fileName));
            return LayoutExtractionResult.Failed(
                "Document layout extraction is temporarily unavailable due to repeated service failures. Please try again in a few minutes.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Document Intelligence layout extraction timed out after {Timeout}s for a {FileExtension} file",
                _options.DocIntelTimeoutSeconds, FileKind(fileName));
            _circuitRegistry?.RecordFailure(CircuitBreakerRegistry.DocumentIntelligence);
            return LayoutExtractionResult.Failed(
                $"Document layout extraction took too long (exceeded {_options.DocIntelTimeoutSeconds}s timeout). Please try again later.");
        }
        catch (RequestFailedException ex)
        {
            // 400s already returned Failed inside the core; anything reaching here was rethrown for
            // circuit-breaker tracking — surface as a Failed result (this path never throws).
            _logger.LogError(ex, "Document Intelligence layout API error for a {FileExtension} file: {Status} {Code}",
                FileKind(fileName), ex.Status, ex.ErrorCode);
            return LayoutExtractionResult.Failed(
                "Document Intelligence could not analyze the document layout. Please try again later.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to extract layout from a {FileExtension} file using Document Intelligence", FileKind(fileName));
            return LayoutExtractionResult.Failed(
                $"Failed to extract document layout: {ex.Message}");
        }
    }

    /// <summary>
    /// Core layout call — runs inside the shared circuit breaker (failures recorded/rethrown exactly
    /// like <see cref="ExtractViaDocIntelCoreAsync"/> so both paths trip the same breaker).
    /// </summary>
    private async Task<LayoutExtractionResult> ExtractLayoutCoreAsync(
        Stream fileStream,
        string fileName,
        CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug(
                "Starting Document Intelligence layout extraction for a {FileExtension} file (timeout: {Timeout}s)",
                FileKind(fileName), _options.DocIntelTimeoutSeconds);

            var client = GetDocIntelClient();

            using var memoryStream = new MemoryStream();
            await fileStream.CopyToAsync(memoryStream, cancellationToken);
            var binaryData = BinaryData.FromBytes(memoryStream.ToArray());

            using var timeoutCts = new CancellationTokenSource(
                TimeSpan.FromSeconds(_options.DocIntelTimeoutSeconds));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, timeoutCts.Token);

            var operation = await client.AnalyzeDocumentAsync(
                WaitUntil.Started,
                "prebuilt-layout",
                binaryData,
                cancellationToken: linkedCts.Token);

            var result = await WaitForAnalysisAsync(operation, delay: null, linkedCts.Token);
            _circuitRegistry?.RecordSuccess(CircuitBreakerRegistry.DocumentIntelligence);

            var layout = MapAnalyzeResultToLayout(result);
            _logger.LogInformation(
                "Successfully extracted layout from a {FileExtension} file: {Pages} pages, {Blocks} blocks",
                FileKind(fileName), layout.PageCount, layout.Blocks.Count);

            return LayoutExtractionResult.Succeeded(layout);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Document Intelligence layout extraction timed out after {Timeout}s for a {FileExtension} file",
                _options.DocIntelTimeoutSeconds, FileKind(fileName));
            _circuitRegistry?.RecordFailure(CircuitBreakerRegistry.DocumentIntelligence);
            throw;
        }
        catch (RequestFailedException ex) when (ex.Status == 400)
        {
            // Client-side (bad document) — don't count toward circuit breaker.
            _logger.LogWarning(ex,
                "Document Intelligence could not process layout for a {FileExtension} file - invalid or unsupported format",
                FileKind(fileName));
            return LayoutExtractionResult.Failed(
                "The document format is invalid or unsupported by Document Intelligence.");
        }
        catch (Exception ex) when (IsDocIntelCredentialRejection(ex))
        {
            _logger.LogError(ex, "Document Intelligence rejected the credential for layout of a {FileExtension} file", FileKind(fileName));
            return LayoutExtractionResult.Failed(DocIntelCredentialRejectedMessage);
        }
        catch (RequestFailedException ex)
        {
            _logger.LogError(ex, "Document Intelligence layout API error for a {FileExtension} file: {Status} {Code}",
                FileKind(fileName), ex.Status, ex.ErrorCode);
            _circuitRegistry?.RecordFailure(CircuitBreakerRegistry.DocumentIntelligence);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to extract layout from a {FileExtension} file using Document Intelligence", FileKind(fileName));
            _circuitRegistry?.RecordFailure(CircuitBreakerRegistry.DocumentIntelligence);
            throw;
        }
    }

    /// <summary>
    /// Maps an Azure DI <c>prebuilt-layout</c> <see cref="AnalyzeResult"/> to the neutral
    /// <see cref="Services.Ai.PublicContracts.DocumentLayout"/> contract. Document order is
    /// reconstructed by span offset; paragraphs whose spans fall inside a table's spans are the
    /// table's own cell content and are NOT emitted as loose paragraphs (the layout model reports
    /// them twice).
    /// </summary>
    internal static Services.Ai.PublicContracts.DocumentLayout MapAnalyzeResultToLayout(AnalyzeResult result)
    {
        var pageCount = result.Pages?.Count ?? 0;

        // Table span ranges (a table may carry multiple spans) — used to dedupe cell paragraphs.
        var tables = result.Tables ?? (IReadOnlyList<DocumentTable>)Array.Empty<DocumentTable>();
        var tableRanges = tables
            .SelectMany(t => t.Spans ?? (IReadOnlyList<DocumentSpan>)Array.Empty<DocumentSpan>())
            .Select(s => (Start: s.Offset, End: s.Offset + s.Length))
            .ToList();

        // Ordered emission list: (offset, block).
        var ordered = new List<(int Offset, Services.Ai.PublicContracts.DocumentLayoutBlock Block)>();

        var paragraphs = result.Paragraphs ?? (IReadOnlyList<DocumentParagraph>)Array.Empty<DocumentParagraph>();
        foreach (var paragraph in paragraphs)
        {
            var text = paragraph.Content?.Trim() ?? string.Empty;
            if (text.Length == 0)
            {
                continue;
            }

            var offset = paragraph.Spans is { Count: > 0 } spans ? spans[0].Offset : int.MaxValue;
            if (tableRanges.Any(r => offset >= r.Start && offset < r.End))
            {
                continue; // table-cell content — carried by the table block below
            }

            ordered.Add((offset, new Services.Ai.PublicContracts.DocumentLayoutBlock
            {
                Paragraph = new Services.Ai.PublicContracts.DocumentLayoutParagraph(
                    text,
                    MapParagraphRole(paragraph.Role?.ToString()),
                    paragraph.BoundingRegions is { Count: > 0 } regions ? regions[0].PageNumber : 0),
            }));
        }

        foreach (var table in tables)
        {
            var cells = (table.Cells ?? (IReadOnlyList<DocumentTableCell>)Array.Empty<DocumentTableCell>())
                .Select(c => new Services.Ai.PublicContracts.DocumentLayoutTableCell(
                    RowIndex: c.RowIndex,
                    ColumnIndex: c.ColumnIndex,
                    RowSpan: Math.Max(1, c.RowSpan.GetValueOrDefault(1)),
                    ColumnSpan: Math.Max(1, c.ColumnSpan.GetValueOrDefault(1)),
                    Text: c.Content?.Trim() ?? string.Empty,
                    IsHeader: c.Kind is not null &&
                              (c.Kind == DocumentTableCellKind.ColumnHeader || c.Kind == DocumentTableCellKind.RowHeader)))
                .ToList();

            var offset = table.Spans is { Count: > 0 } spans ? spans[0].Offset : int.MaxValue;
            ordered.Add((offset, new Services.Ai.PublicContracts.DocumentLayoutBlock
            {
                Table = new Services.Ai.PublicContracts.DocumentLayoutTable(
                    RowCount: table.RowCount,
                    ColumnCount: table.ColumnCount,
                    Cells: cells,
                    PageNumber: table.BoundingRegions is { Count: > 0 } regions ? regions[0].PageNumber : 0),
            }));
        }

        return new Services.Ai.PublicContracts.DocumentLayout
        {
            PageCount = pageCount,
            Blocks = ordered.OrderBy(e => e.Offset).Select(e => e.Block).ToList(),
        };
    }

    private static Services.Ai.PublicContracts.DocumentLayoutParagraphRole MapParagraphRole(string? role)
        => role?.ToLowerInvariant() switch
        {
            "title" => Services.Ai.PublicContracts.DocumentLayoutParagraphRole.Title,
            "sectionheading" => Services.Ai.PublicContracts.DocumentLayoutParagraphRole.SectionHeading,
            "pageheader" => Services.Ai.PublicContracts.DocumentLayoutParagraphRole.PageHeader,
            "pagefooter" => Services.Ai.PublicContracts.DocumentLayoutParagraphRole.PageFooter,
            "pagenumber" => Services.Ai.PublicContracts.DocumentLayoutParagraphRole.PageNumber,
            "footnote" => Services.Ai.PublicContracts.DocumentLayoutParagraphRole.Footnote,
            "formulablock" => Services.Ai.PublicContracts.DocumentLayoutParagraphRole.Formula,
            _ => Services.Ai.PublicContracts.DocumentLayoutParagraphRole.Body,
        };

    /// <summary>
    /// What a log line or an unsupported-type result says about a file: its type, never its name (GitHub #3443). Files
    /// reach this extractor from uploads that are otherwise kept out of the logs. Only a known file type is named
    /// (<see cref="KnownFileTypes"/>); anything else after the last dot can be part of the name ("Letter to Mr.Brown"),
    /// so it is "(other)". A name with no extension is "(none)".
    /// </summary>
    internal static string FileKind(string? fileName)
    {
        var extension = Path.GetExtension(fileName ?? string.Empty);
        if (string.IsNullOrEmpty(extension) || extension == ".")
        {
            return "(none)";
        }

        return KnownFileTypes.Contains(extension) ? extension.ToLowerInvariant() : "(other)";
    }

    /// <summary>
    /// File types a log line may name: the extractor's default types (<see cref="DocumentIntelligenceOptions.SupportedFileTypes"/>)
    /// and other common document, image, email and archive types, so an unsupported but ordinary file is still recognisable.
    /// </summary>
    private static readonly HashSet<string> KnownFileTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".json", ".csv", ".tsv", ".xml", ".html", ".htm", ".rtf", ".odt", ".ods", ".odp",
        ".pdf", ".doc", ".docx", ".docm", ".dot", ".dotx", ".xls", ".xlsx", ".xlsm", ".xlsb", ".ppt", ".pptx", ".pptm",
        ".vsd", ".vsdx", ".one", ".pages", ".numbers", ".key",
        ".png", ".jpg", ".jpeg", ".gif", ".tif", ".tiff", ".bmp", ".webp", ".heic", ".svg",
        ".eml", ".msg", ".ics", ".vcf",
        ".zip", ".7z", ".rar", ".gz", ".tar",
        ".mp3", ".mp4", ".wav", ".mov",
    };

    /// <summary>
    /// Check if a file extension is supported for extraction.
    /// </summary>
    public bool IsSupported(string extension)
    {
        var ext = extension.StartsWith('.') ? extension : $".{extension}";
        return _options.IsFileTypeSupported(ext.ToLowerInvariant());
    }

    /// <summary>
    /// Get the extraction method for a file extension.
    /// </summary>
    public ExtractionMethod? GetMethod(string extension)
    {
        var ext = extension.StartsWith('.') ? extension : $".{extension}";
        return _options.GetExtractionMethod(ext.ToLowerInvariant());
    }
}
