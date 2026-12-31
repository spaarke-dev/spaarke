using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Identity;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Ai.Safety;

/// <summary>
/// Calls the Azure AI Content Safety Prompt Shields REST API to detect prompt injection attacks.
///
/// API reference: POST {endpoint}/contentsafety/text:shieldPrompt?api-version=2024-09-01
///
/// Failure modes (all fail-open to preserve availability):
///   - HTTP 429 (throttled)  → log warning, return <see cref="PromptShieldResult.FailOpen"/>
///   - HTTP 5xx (server err) → log warning, return <see cref="PromptShieldResult.FailOpen"/>
///   - Timeout               → log warning, return <see cref="PromptShieldResult.FailOpen"/>
///   - Text not accepted     → log warning, return
///     <see cref="PromptShieldResult.FailOpenInputNotAccepted"/>
///   - Network error         → log warning, return <see cref="PromptShieldResult.FailOpen"/>
///   - Auth failure (HTTP 401/403, or no token) → log ERROR, return
///     <see cref="PromptShieldResult.FailOpenAuthRefused"/> — a distinct outcome
///     (<c>failed_open_auth</c>), because it is not transient (task 230b)
///
/// Long text goes out in several calls (<see cref="PromptShieldCallPlan"/>). A hit in any of them blocks; the scan
/// counts as checked only when every call was answered.
///
/// Auth is attached by <see cref="ContentSafetyAuthHandler"/> on the named HttpClient
/// (managed-identity bearer or API key — assessment rec 3). Every scan outcome is counted
/// on the <c>ai.safety.shield_evaluations</c> counter (<see cref="AiTelemetry"/>) so the
/// fail-open rate is observable (assessment rec 2a).
///
/// ADR-015: prompt content and document text are NEVER logged.
/// Only counts (documents, parts, characters), the service's status and error code, outcome, and timing are logged.
/// </summary>
public sealed class PromptShieldService : IPromptShieldService
{
    /// <summary>Named HttpClient registered in <see cref="Infrastructure.DI.AiSafetyModule"/>.</summary>
    public const string HttpClientName = "ContentSafety";

    internal const string ApiPath = "contentsafety/text:shieldPrompt";
    internal const string ApiVersion = "2024-09-01";

    /// <summary>Configuration key for the Prompt Shield call deadline, in milliseconds.</summary>
    public const string TimeoutMsConfigKey = "AiSafety:PromptShield:TimeoutMs";

    /// <summary>
    /// Default hard deadline for the Content Safety call within the streaming first-token budget.
    /// </summary>
    /// <remarks>
    /// <para><b>Raised from 100ms to 500ms on 2026-08-23</b> (auth-v4 task 050 / FR-E1) on the
    /// strength of a measurement, after the 100ms budget was found to make the perimeter
    /// unconditionally inoperative.</para>
    /// <para><b>The evidence.</b> Over the full 90-day App Insights retention window, dev recorded
    /// <b>122 Prompt Shield scans and ZERO completions</b> — every one cancelled at the 100ms
    /// deadline and failed OPEN, while <c>AiSafety:PromptShield:ChatPipelineEnabled=true</c> asserted
    /// the perimeter was live. Auth was never the cause
    /// (<c>DefaultAzureCredential.GetToken</c> averages 7ms, p95 1ms, and the token is cached).
    /// Direct timing of <c>text:shieldPrompt</c> on 2026-08-23, warm connection, 8 samples:
    /// <b>total 261–351ms (p50 ≈ 272ms)</b> with ~57ms of that connection RTT, i.e. roughly
    /// <b>205–295ms of server processing</b>. The API cannot answer in 100ms from anywhere.</para>
    /// <para>The BFF (<c>West US 2</c>) also calls this account <b>cross-region</b> (<c>eastus</c>),
    /// which adds RTT to every scan. Co-locating them is the cheapest latency win available and would
    /// justify lowering this value again — measure before doing so.</para>
    /// <para>500ms = measured p95 (~350ms) plus headroom for cross-region variance. It is a real
    /// pre-first-token cost on every chat turn, and it is the price of the perimeter doing anything
    /// at all; the previous value bought 0% coverage for 100ms. Tune via
    /// <see cref="TimeoutMsConfigKey"/>. Watch <c>ai.safety.shield_evaluations</c> /
    /// <c>scripts/kql/ai-metering/shield-coverage.kql</c> for a non-zero completed count — that is
    /// the only proof this perimeter works.</para>
    /// </remarks>
    public const int DefaultTimeoutMs = 500;

    /// <summary>
    /// Time limit of a whole scan that needs more than one call. Measured on dev, 2026-12-31: 24 full calls, 8 at once, took 1.4 s
    /// (single call p50 0.36 s, slowest 1.0 s), so <see cref="MaxCalls"/> take about 4 s and one slow call does not end the scan.
    /// </summary>
    internal static readonly TimeSpan LongScanTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Least time limit of a scan that is one call and carries documents: such a call is often full, and the slowest full call
    /// measured was 1.0 s.
    /// </summary>
    internal static readonly TimeSpan DocumentCallTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Least time limit of a typed message alone until one scan has completed in this process. The first scan is slower than the
    /// ones after it (dev, 17 to 31 December 2026: 10 first scans, 32 later ones).
    /// </summary>
    internal static readonly TimeSpan FirstScanTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The most calls that one scan makes. A scan of this size is 6% of what the service allows in 10 seconds (1,000 calls, S0).
    /// </summary>
    internal const int MaxCalls = 64;

    internal const int MaxCallsAtOnce = 8;

    /// <summary>
    /// Hard deadline for a scan of a typed message alone that is one call, once a scan has completed (<see cref="FirstScanTimeout"/>).
    /// See <see cref="DefaultTimeoutMs"/>.
    /// </summary>
    private readonly TimeSpan _callTimeout;

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly PromptShieldTelemetry _telemetry;
    private readonly AiTelemetry _aiTelemetry;
    private readonly ILogger<PromptShieldService> _logger;

    public PromptShieldService(
        IHttpClientFactory httpClientFactory,
        PromptShieldTelemetry telemetry,
        AiTelemetry aiTelemetry,
        ILogger<PromptShieldService> logger,
        IConfiguration? configuration = null)
    {
        _httpClientFactory = httpClientFactory;
        _telemetry = telemetry;
        _aiTelemetry = aiTelemetry;
        _logger = logger;

        // Nullable + default keeps existing fixtures compiling (the shape CLAUDE.md prescribes).
        var configured = configuration?.GetValue<int?>(TimeoutMsConfigKey) ?? DefaultTimeoutMs;
        _callTimeout = TimeSpan.FromMilliseconds(configured > 0 ? configured : DefaultTimeoutMs);
    }

    /// <inheritdoc/>
    public async Task<PromptShieldResult> ScanAsync(PromptShieldRequest request, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        var plan = PromptShieldCallPlan.Build(request);
        var calls = plan.Count > MaxCalls ? plan.Take(MaxCalls).ToList() : plan;
        var limit = LimitFor(calls);

        var answers = await CallAllAsync(calls, limit, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        sw.Stop();
        var latencyMs = sw.Elapsed.TotalMilliseconds;

        // ADR-015: log only outcome, counts and codes, never prompt text or a file name.
        var docCount = request.Documents?.Count ?? 0;
        var chars = request.UserMessage.Length + (request.Documents?.Sum(d => (long)d.Length) ?? 0);

        // One hit in any part blocks, whatever happened to the other parts.
        var userHit = answers.Any(a => a.UserAttack);
        var blockedDocuments = answers.SelectMany(a => a.BlockedDocuments).Distinct().Order().ToList();
        if (userHit || blockedDocuments.Count > 0)
        {
            var blocked = new PromptShieldResult(
                IsBlocked: true,
                BlockReason: userHit ? PromptShieldBlockReason.UserInjection : PromptShieldBlockReason.DocumentInjection,
                DetectedAttackType: userHit ? "UserPromptAttack" : "DocumentAttack",
                BlockedDocumentIndexes: userHit ? [] : blockedDocuments,
                LatencyMs: latencyMs);
            LogComplete(blocked, docCount, plan.Count, chars);
            _telemetry.RecordScan(blocked, latencyMs);
            _aiTelemetry.RecordShieldEvaluation(AiTelemetry.ShieldOutcomeBlocked);
            return blocked;
        }

        // Only a scan in which every part was answered counts as checked.
        if (plan.Count == calls.Count && answers.All(a => a.State == CallState.Answered))
        {
            var safe = PromptShieldResult.Safe(latencyMs);
            LogComplete(safe, docCount, plan.Count, chars);
            _telemetry.RecordScan(safe, latencyMs);
            _aiTelemetry.RecordShieldEvaluation(AiTelemetry.ShieldOutcomeCompleted);
            return safe;
        }

        return NotCheckedInFull(answers, plan.Count, limit, docCount, chars, latencyMs);
    }

    private TimeSpan LimitFor(IReadOnlyList<PromptShieldCallPlan.Call> calls)
    {
        if (calls.Count > 1)
        {
            return LongScanTimeout;
        }

        var least = calls[0].Documents.Count > 0 ? DocumentCallTimeout
            : _telemetry.HasCompletedScan ? TimeSpan.Zero
            : FirstScanTimeout;
        return _callTimeout < least ? least : _callTimeout;
    }

    private void LogComplete(PromptShieldResult result, int docCount, int parts, long chars) =>
        _logger.LogInformation(
            "PromptShield scan complete: isBlocked={IsBlocked}, reason={BlockReason}, " +
            "docCount={DocCount}, parts={Parts}, chars={Chars}, latencyMs={LatencyMs:F1}",
            result.IsBlocked, result.BlockReason, docCount, parts, chars, result.LatencyMs);

    /// <summary>
    /// At least one part has no answer. The scan is recorded once, under its gravest cause: refused identity, then the text itself,
    /// then the time limit, then any other failure. The caller decides what happens: the chat uses a text that was not accepted in
    /// full only as far as a scan of its own accepts it, and goes on after the other causes.
    /// </summary>
    private PromptShieldResult NotCheckedInFull(
        CallAnswer[] answers, int parts, TimeSpan limit, int docCount, long chars, double latencyMs)
    {
        var answered = answers.Count(a => a.State == CallState.Answered);

        if (answers.FirstOrDefault(a => a.State == CallState.AuthRefused) is { } auth)
        {
            // The managed identity has no token, or Content Safety refuses it: every scan fails open until it is fixed.
            _logger.LogError(auth.Exception,
                "PromptShield AUTH FAILURE: Content Safety refused the BFF identity or gave no token (HTTP {StatusCode}). Failing open — " +
                "every request proceeds to the LLM unshielded until the credential is fixed and the identity holds " +
                "Cognitive Services User on the Content Safety account. docCount={DocCount}",
                auth.StatusCode, docCount);
            return Record("auth", AiTelemetry.ShieldOutcomeFailedOpenAuth, PromptShieldResult.FailOpenAuthRefused(latencyMs));
        }

        var refused = answers.FirstOrDefault(a => a.State == CallState.InputRefused);
        if (refused is not null || parts > answers.Length)
        {
            _logger.LogWarning(
                "PromptShield scan not complete: the text was not accepted in full (HTTP {StatusCode}, code={ErrorCode}). " +
                "The caller decides what is used. parts={Parts}, answered={Answered}, maxParts={MaxParts}, chars={Chars}, docCount={DocCount}, latencyMs={LatencyMs:F1}",
                refused?.StatusCode, refused?.ErrorCode ?? "-", parts, answered, MaxCalls, chars, docCount, latencyMs);
            return Record("input", AiTelemetry.ShieldOutcomeFailedOpenInput, PromptShieldResult.FailOpenInputNotAccepted(latencyMs));
        }

        if (answers.Any(a => a.State == CallState.TimedOut))
        {
            _logger.LogWarning(
                "PromptShield scan timed out after {LatencyMs:F1}ms (limit={LimitMs}ms). Failing open — request will proceed to LLM. " +
                "parts={Parts}, answered={Answered}, chars={Chars}, docCount={DocCount}",
                latencyMs, limit.TotalMilliseconds, parts, answered, chars, docCount);
            return Record("timeout", AiTelemetry.ShieldOutcomeFailedOpenTimeout, PromptShieldResult.FailOpen(latencyMs));
        }

        var failed = answers.First(a => a.State == CallState.Failed);
        _logger.LogWarning(failed.Exception,
            "PromptShield scan failed after {LatencyMs:F1}ms (HTTP {StatusCode}). Failing open — request will proceed to LLM. " +
            "parts={Parts}, answered={Answered}, chars={Chars}, docCount={DocCount}",
            latencyMs, failed.StatusCode, parts, answered, chars, docCount);
        return Record("error", AiTelemetry.ShieldOutcomeFailedOpenError, PromptShieldResult.FailOpen(latencyMs));

        PromptShieldResult Record(string cause, string outcome, PromptShieldResult result)
        {
            _telemetry.RecordFailOpen(cause, latencyMs);
            _aiTelemetry.RecordShieldEvaluation(outcome);
            return result;
        }
    }

    // =========================================================================
    // Private: API calls
    // =========================================================================

    private enum CallState { TimedOut, Answered, InputRefused, AuthRefused, Failed }

    private sealed record CallAnswer(CallState State)
    {
        /// <summary>Also the answer of a call that was never started before the time limit.</summary>
        public static readonly CallAnswer TimedOut = new(CallState.TimedOut);

        public bool UserAttack { get; init; }
        public IReadOnlyList<int> BlockedDocuments { get; init; } = [];
        public int? StatusCode { get; init; }
        public string? ErrorCode { get; init; }
        public Exception? Exception { get; init; }

        public bool IsHit => UserAttack || BlockedDocuments.Count > 0;
    }

    /// <summary>Makes the calls, a few at once, until all are answered, one finds an attack, or the time limit is reached.</summary>
    private async Task<CallAnswer[]> CallAllAsync(
        IReadOnlyList<PromptShieldCallPlan.Call> calls, TimeSpan limit, CancellationToken ct)
    {
        var answers = new CallAnswer[calls.Count];
        Array.Fill(answers, CallAnswer.TimedOut);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(limit);

        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxCallsAtOnce, CancellationToken = stop.Token };
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, calls.Count), options, async (i, token) =>
            {
                answers[i] = await CallApiAsync(calls[i], token).ConfigureAwait(false);
                if (answers[i].IsHit)
                {
                    await stop.CancelAsync().ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The answers say which calls were made; the caller decides between a hit, the time limit and its own cancellation.
        }

        return answers;
    }

    private async Task<CallAnswer> CallApiAsync(PromptShieldCallPlan.Call call, CancellationToken ct)
    {
        try
        {
            // Auth (managed-identity bearer OR Ocp-Apim-Subscription-Key) is attached by ContentSafetyAuthHandler on the
            // named client pipeline (assessment rec 3). The time limit is the scan's token; the client's own timeout is
            // set for GroundednessCheckService, which shares the client.
            var client = _httpClientFactory.CreateClient(HttpClientName);
            client.Timeout = Timeout.InfiniteTimeSpan;

            var body = new PromptShieldApiRequest(
                call.Prompt,
                call.Documents.Count > 0 ? call.Documents.Select(d => d.Text).ToList() : null);

            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{ApiPath}?api-version={ApiVersion}")
            {
                Content = new StringContent(JsonSerializer.Serialize(body, SerializerOptions), Encoding.UTF8, "application/json"),
            };

            using var response = await client.SendAsync(httpRequest, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new CallAnswer(CallState.AuthRefused) { StatusCode = status };
            }

            var responseBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge)
            {
                return new CallAnswer(CallState.InputRefused) { StatusCode = status, ErrorCode = ReadErrorCode(responseBody) };
            }

            return response.IsSuccessStatusCode
                ? ReadAnswer(responseBody, call) with { StatusCode = status }
                : new CallAnswer(CallState.Failed) { StatusCode = status };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return CallAnswer.TimedOut;
        }
        catch (Exception ex) when (ex is AuthenticationFailedException or CredentialUnavailableException)
        {
            return new CallAnswer(CallState.AuthRefused) { Exception = ex };
        }
        catch (Exception ex)
        {
            return new CallAnswer(CallState.Failed) { Exception = ex };
        }
    }

    /// <summary>An answer counts only when it has a verdict for everything that the call sent.</summary>
    private static CallAnswer ReadAnswer(string json, PromptShieldCallPlan.Call call)
    {
        var response = JsonSerializer.Deserialize<PromptShieldApiResponse>(json, SerializerOptions);
        var documents = response?.DocumentsAnalysis ?? [];

        var userAttack = response?.UserPromptAnalysis?.AttackDetected == true;
        var blocked = call.Documents
            .Where((_, i) => i < documents.Count && documents[i]?.AttackDetected == true)
            .Select(d => d.DocumentIndex)
            .ToList();

        var complete = (call.Prompt.Length == 0 || response?.UserPromptAnalysis?.AttackDetected is not null)
            && documents.Count >= call.Documents.Count
            && documents.All(d => d?.AttackDetected is not null);

        return new CallAnswer(complete ? CallState.Answered : CallState.Failed) { UserAttack = userAttack, BlockedDocuments = blocked };
    }

    /// <summary>The service's error code only. Its message is not read, and anything but a short plain word is dropped (ADR-015).</summary>
    private static string? ReadErrorCode(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var code = document.RootElement.GetProperty("error").GetProperty("code").GetString();
            return code is { Length: > 0 and <= 40 } && code.All(char.IsAsciiLetterOrDigit) ? code : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    // =========================================================================
    // Private: API contract DTOs (internal, not part of the public surface)
    // =========================================================================

    private sealed record PromptShieldApiRequest(
        [property: JsonPropertyName("userPrompt")] string UserPrompt,
        [property: JsonPropertyName("documents")] List<string>? Documents);

    private sealed class PromptShieldApiResponse
    {
        [JsonPropertyName("userPromptAnalysis")]
        public PromptShieldAnalysis? UserPromptAnalysis { get; init; }

        [JsonPropertyName("documentsAnalysis")]
        public List<PromptShieldAnalysis>? DocumentsAnalysis { get; init; }
    }

    private sealed class PromptShieldAnalysis
    {
        [JsonPropertyName("attackDetected")]
        public bool? AttackDetected { get; init; }
    }
}
