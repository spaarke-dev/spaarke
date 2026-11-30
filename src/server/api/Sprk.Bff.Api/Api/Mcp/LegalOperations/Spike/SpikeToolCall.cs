using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;
using Sprk.Bff.Api.Api.Signals;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Spike;

// SPIKE BRANCH ONLY (specialist-legal-agents-r1 task 011; spec FR-02, FR-03, NFR-05). NEVER MERGED.
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: McpToolResults.FromError (the isError shape) and DecisionToolCall (closed arguments, one telemetry line) in Decisions/.
//   Extension: it reuses McpToolResults.FromError; DecisionToolCall's argument check takes one optional argument and its errors use the
//     decision slice's reason codes, while the spike needs one REQUIRED argument and the FR-02 codes NO_PROFILE / CALLER_UNRESOLVED.
//   Cost of doing nothing: FR-02's fail-closed codes and FR-03's header-name record would not exist.

/// <summary>
/// One spike tool call's result plus what its telemetry line records: the profile served or used (its version only is logged), the
/// identifier-only reason behind a fail-closed result, and the document length received (the review tool only).
/// </summary>
internal sealed record SpikeToolRun(CallToolResult Result, SpikeTestProfile? Profile, string? Reason = null, int? DocumentChars = null);

/// <summary>What the two spike tools share: their reason codes, the closed one-argument check, the header-name line and the telemetry line.</summary>
internal static class SpikeToolCall
{
    /// <summary>FR-02: the caller did not resolve to an active systemuser (or there is no signed-in caller).</summary>
    public const string CallerUnresolved = "CALLER_UNRESOLVED";

    /// <summary>FR-02: the caller resolved, but no test profile is keyed to that systemuserid for this function.</summary>
    public const string NoProfile = "NO_PROFILE";

    /// <summary>The call's arguments are not the tool's one argument.</summary>
    public const string InvalidArgument = "INVALID_ARGUMENT";

    /// <summary>The caller lookup itself failed (a Dataverse error, not an unmatched user). Retryable; never a profile.</summary>
    public const string CallerLookupFailed = "CALLER_LOOKUP_FAILED";

    /// <summary>AI is switched off in this environment (the Null facade). Report it; never a profile.</summary>
    public const string AiDisabled = "AI_DISABLED";

    /// <summary>The profile's model tier has no configured deployment; the review was not run on a fallback model.</summary>
    public const string ModelTierUnavailable = "MODEL_TIER_UNAVAILABLE";

    /// <summary>The review could not run (Action missing, a position not bound, the model call failed, AI switched off).</summary>
    public const string ReviewFailed = "REVIEW_FAILED";

    public const string Ok = "ok";
    public const string Exception = "exception";
    public const string Cancelled = "cancelled";

    /// <summary>Most header names one line records; the rest are counted, not named.</summary>
    public const int MaxHeaderNames = 64;

    /// <summary>Longest header name recorded; a longer one is cut.</summary>
    public const int MaxHeaderNameChars = 80;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>An <c>isError</c> result with <paramref name="reasonCode"/> and a fix-the-call message (fixed text; never a value).</summary>
    public static CallToolResult Error(string reasonCode, string message, int status, string? correlationId) =>
        McpToolResults.FromError(new DecisionToolError(reasonCode, message, status), correlationId);

    /// <summary>A successful result: <paramref name="text"/> as <c>content</c>, <paramref name="structured"/> as <c>structuredContent</c>.</summary>
    public static CallToolResult Success(string text, object structured) =>
        new()
        {
            Content = [new TextContentBlock { Text = text }],
            StructuredContent = JsonSerializer.SerializeToElement(structured, Json),
        };

    /// <summary>
    /// The value of the one REQUIRED string argument <paramref name="name"/>, or an <see cref="InvalidArgument"/> error when it is
    /// absent, not a non-blank string, longer than <paramref name="maxChars"/>, or accompanied by any other argument.
    /// </summary>
    public static bool TryReadRequiredString(
        IDictionary<string, JsonElement>? arguments, string toolName, string name, int maxChars, string? correlationId, out string value, out CallToolResult? error)
    {
        value = string.Empty;
        error = null;
        if (arguments is null || arguments.Keys.Any(k => !string.Equals(k, name, StringComparison.Ordinal)))
        {
            error = Error(InvalidArgument, $"{toolName} takes exactly one argument, '{name}'. Send the call again with only '{name}'.", 400, correlationId);
            return false;
        }

        if (!arguments.TryGetValue(name, out var element) || element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
        {
            error = Error(InvalidArgument, $"{toolName} needs '{name}' as a non-empty string.", 400, correlationId);
            return false;
        }

        value = element.GetString()!;
        if (value.Length > maxChars)
        {
            error = Error(InvalidArgument, $"'{name}' is longer than {maxChars} characters.", 400, correlationId);
            return false;
        }

        return true;
    }

    /// <summary>
    /// FR-03 / NFR-05: the NAMES of the request's headers, never a value. Sorted (ordinal, case-insensitive), capped at
    /// <see cref="MaxHeaderNames"/>, each cut to <see cref="MaxHeaderNameChars"/> and reduced to header-token characters, so the line
    /// carries nothing a caller can smuggle. <c>Authorization</c> and <c>Cookie</c> appear as names only, like any other header.
    /// </summary>
    public static IReadOnlyList<string> HeaderNames(HttpContext? http)
    {
        if (http is null)
        {
            return [];
        }

        return http.Request.Headers.Keys
            .Select(SafeName)
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The Copilot conversation header (G3 run-key candidate, found 2026-11-30); its value is logged only as <see cref="HeaderValueHash"/>.</summary>
    public const string ConversationIdHeader = "X-Microsoft-AI-ConversationId";

    /// <summary>The Copilot agent header (G3 agent-identity candidate, found 2026-11-30); its value is logged only as <see cref="HeaderValueHash"/>.</summary>
    public const string AgentIdHeader = "X-Microsoft-AI-AgentId";

    /// <summary>What <see cref="HeaderValueHash"/> returns when the header is missing or empty.</summary>
    public const string AbsentHash = "absent";

    /// <summary>Hex characters kept from the HMAC (48 bits): enough to tell a few test chats or agents apart, too short to be a lookup key.</summary>
    public const int HashHexChars = 12;

    // A random key made once per process and never logged or stored: a hash compares values only within one BFF process
    // (a restart or another instance changes every hash), and nobody, including us, can recompute it from a known value.
    private static readonly byte[] HashKey = RandomNumberGenerator.GetBytes(32);

    /// <summary>
    /// G3 (owner go 2026-11-30, "Yes, add the hash"): a keyed hash of the VALUE of <paramref name="headerName"/>, so the log can show
    /// whether two calls carried the same value (same chat? same agent?) without ever holding the value. HMAC-SHA256 under the
    /// per-process <see cref="HashKey"/>, first <see cref="HashHexChars"/> hex characters; <see cref="AbsentHash"/> when missing.
    /// Used only for <see cref="ConversationIdHeader"/> and <see cref="AgentIdHeader"/>; never for a credential header.
    /// </summary>
    public static string HeaderValueHash(HttpContext? http, string headerName)
    {
        if (http is null || !http.Request.Headers.TryGetValue(headerName, out var values) || string.IsNullOrEmpty(values.ToString()))
        {
            return AbsentHash;
        }

        var mac = HMACSHA256.HashData(HashKey, Encoding.UTF8.GetBytes(values.ToString()));
        return Convert.ToHexStringLower(mac)[..HashHexChars];
    }

    /// <summary>
    /// The one header-name line per call (FR-03). Names only; the count includes any names beyond the cap. It also carries the keyed
    /// hashes of the two G3 header values (<see cref="HeaderValueHash"/>), never the values.
    /// </summary>
    public static void LogHeaderNames(ILogger logger, string toolName, HttpContext? http)
    {
        var names = HeaderNames(http);
        logger.LogInformation(
            "MCP spike tool {ToolName} request header names ({HeaderCount}): {HeaderNames}; value hashes ConversationId {ConversationIdHash}, AgentId {AgentIdHash}; correlation {CorrelationId}.",
            toolName,
            names.Count,
            string.Join(",", names.Take(MaxHeaderNames)),
            HeaderValueHash(http, ConversationIdHeader),
            HeaderValueHash(http, AgentIdHeader),
            http?.TraceIdentifier);
    }

    /// <summary>
    /// The one telemetry line per call: tool, outcome, the identifier-only reason behind it (for example the caller resolver's
    /// <c>lookup-failed</c>; never a value), profileVersion (a test label, not an identity), the document length received (the review
    /// tool only), latency, correlation.
    /// </summary>
    public static void LogCompleted(
        ILogger logger, string toolName, string outcome, string? reason, string? profileVersion, int? documentChars, TimeSpan elapsed, string? correlationId) =>
        logger.LogInformation(
            "MCP spike tool {ToolName} completed: outcome {Outcome}, reason {Reason}, profileVersion {ProfileVersion}, documentChars {DocumentChars}, {ElapsedMs} ms, correlation {CorrelationId}.",
            toolName, outcome, reason ?? "none", profileVersion ?? "none", (object?)documentChars ?? "n/a", (long)elapsed.TotalMilliseconds, correlationId);

    /// <summary>
    /// The outcome to log once the call has ended: <see cref="Cancelled"/> when it ended by an exception after
    /// <paramref name="cancellationToken"/> fired (the client went away), otherwise <paramref name="outcome"/> unchanged.
    /// </summary>
    public static string FinalOutcome(string outcome, CancellationToken cancellationToken) =>
        outcome == Exception && cancellationToken.IsCancellationRequested ? Cancelled : outcome;

    /// <summary>The <c>outcome</c> of <paramref name="result"/>: <see cref="Ok"/> or the error's <c>reasonCode</c>.</summary>
    public static string OutcomeOf(CallToolResult result) =>
        result.IsError == true
        && result.StructuredContent is { ValueKind: JsonValueKind.Object } body
        && body.TryGetProperty("reasonCode", out var code)
        && code.ValueKind == JsonValueKind.String
            ? code.GetString()!
            : Ok;

    private static string SafeName(string name)
    {
        var kept = new string(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.').ToArray());
        return kept.Length > MaxHeaderNameChars ? kept[..MaxHeaderNameChars] : kept;
    }
}
