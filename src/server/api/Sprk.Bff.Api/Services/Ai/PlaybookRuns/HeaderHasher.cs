// specialist-legal-agents-contracts-r2 task 012 (FR-10, NFR-02).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: TrackingTokenSigner (HMAC-SHA256 over a Key Vault key, Communication) and McpIdempotency (an UNKEYED hash). Neither
//     hashes a header for a run record: the signer binds a record tuple for a footer token, and an unkeyed hash of a conversation id
//     can be reversed by anyone who can guess or see ids.
//   Extension: the signer's key handling is reused as a pattern (key bytes from base64, HMAC-SHA256, never logged); its API is a
//     sign/verify token pair for another purpose, so hashing is a separate small type rather than a mode of the signer.
//   Cost of doing nothing: a run row would store the raw X-Microsoft-AI-* values (NFR-02 forbids it) or no run key at all (FR-10).
//
// Placement Justification (.claude/constraints/bff-extensions.md): in the BFF next to its one writer (PlaybookRunRecordStore); it runs
// on the review request's own path. No package added.

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Primitives;

namespace Sprk.Bff.Api.Services.Ai.PlaybookRuns;

/// <summary>What became of one header: it was absent, it was hashed, or it was present but could not be hashed (no key).</summary>
public enum HeaderHashState
{
    /// <summary>The request did not carry the header (for example Cowork sends no agent id). Recorded as absent.</summary>
    Absent,

    /// <summary>The header was hashed with the key; <see cref="HeaderHash.Value"/> holds the hash.</summary>
    Hashed,

    /// <summary>The header was present but no usable key is configured; nothing is recorded and the raw value is dropped.</summary>
    Unavailable,
}

/// <summary>The outcome of hashing one header. <see cref="Value"/> is a keyed hash or null; it is never the raw header value.</summary>
public readonly record struct HeaderHash(HeaderHashState State, string? Value)
{
    /// <summary>The header was absent.</summary>
    public static HeaderHash Absent { get; } = new(HeaderHashState.Absent, null);

    /// <summary>The header was present and could not be hashed.</summary>
    public static HeaderHash Unavailable { get; } = new(HeaderHashState.Unavailable, null);

    /// <summary>
    /// What a run row records: the hash, nothing for an absent header, and <see cref="HeaderHasher.UnavailableMarker"/> for a header that
    /// was sent but could not be hashed, so "Copilot sent it" is never recorded as "absent" (FR-10) and such a run never matches a
    /// request that has no header.
    /// </summary>
    public string? RecordedValue => State switch
    {
        HeaderHashState.Hashed => Value,
        HeaderHashState.Unavailable => HeaderHasher.UnavailableMarker,
        _ => null,
    };
}

/// <summary>The two Microsoft AI headers of one request, hashed.</summary>
public sealed record AiRunHeaderHashes(HeaderHash Conversation, HeaderHash Agent)
{
    /// <summary>A request with neither header (a direct REST call).</summary>
    public static AiRunHeaderHashes None { get; } = new(HeaderHash.Absent, HeaderHash.Absent);
}

/// <summary>
/// Keyed hashes of <c>X-Microsoft-AI-ConversationId</c> and <c>X-Microsoft-AI-AgentId</c> for run records (FR-10): the same value gives
/// the same hash on every instance and after every restart (the key is stable), and the raw value is never stored or logged (NFR-02).
/// </summary>
/// <remarks>
/// <para><b>Key.</b> Configuration value <see cref="KeyConfigKey"/>, base64 of at least <see cref="MinKeyBytes"/> random bytes. In a deployed
/// environment it is an App Service Key Vault reference to the secret <see cref="KeyVaultSecretName"/> (root CLAUDE.md §9; the owner
/// creates the secret). It is never in a checked-in config file. Rotating it changes every hash, so it is not rotated on a schedule.</para>
/// <para><b>No key.</b> A missing or short key does not stop a review: a present header hashes to <see cref="HeaderHashState.Unavailable"/>
/// (nothing recorded, raw value dropped) and one warning is logged. It never falls back to an unkeyed hash.</para>
/// <para><b>Format.</b> <c>h1:</c> + lowercase hex of HMAC-SHA256(key, lowercase header name + "\n" + trimmed value): 67 characters. The
/// header name is part of the input, so the same id sent in both headers gives two different hashes.</para>
/// </remarks>
public sealed class HeaderHasher
{
    /// <summary>The conversation header Microsoft 365 Copilot sends with each agent request.</summary>
    public const string ConversationIdHeader = "X-Microsoft-AI-ConversationId";

    /// <summary>The agent header; Cowork does not send it.</summary>
    public const string AgentIdHeader = "X-Microsoft-AI-AgentId";

    /// <summary>The configuration key holding the base64 key (an App Service Key Vault reference in deployed environments).</summary>
    public const string KeyConfigKey = "AgentRuns:HeaderHashKey";

    /// <summary>The Key Vault secret the configuration value references. The name is recorded here; the value never is.</summary>
    public const string KeyVaultSecretName = "Agent-Run-Header-Hash-Key";

    /// <summary>The shortest key accepted: 256 bits.</summary>
    public const int MinKeyBytes = 32;

    /// <summary>Version prefix of every hash, so a later scheme can be told apart.</summary>
    public const string HashPrefix = "h1:";

    /// <summary>Recorded on a run row for a header that was sent but could not be hashed (no key). Never equals a hash.</summary>
    public const string UnavailableMarker = HashPrefix + "unavailable";

    private readonly byte[]? _key;
    private readonly ILogger<HeaderHasher> _logger;
    private int _warned;

    public HeaderHasher(IConfiguration configuration, ILogger<HeaderHasher> logger)
        : this(DecodeKey(configuration?[KeyConfigKey]), logger)
    {
    }

    /// <summary>Test seam: a hasher over explicit key bytes (null or short means unconfigured).</summary>
    internal HeaderHasher(byte[]? key, ILogger<HeaderHasher> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _key = key is { Length: >= MinKeyBytes } ? key : null;
    }

    /// <summary>True when a usable key is configured.</summary>
    public bool IsConfigured => _key is not null;

    /// <summary>Hashes both Microsoft AI headers of a request.</summary>
    public AiRunHeaderHashes HashRequest(IHeaderDictionary? headers)
    {
        if (headers is null)
        {
            return AiRunHeaderHashes.None;
        }

        return new AiRunHeaderHashes(
            Hash(ConversationIdHeader, Read(headers, ConversationIdHeader)),
            Hash(AgentIdHeader, Read(headers, AgentIdHeader)));
    }

    /// <summary>Hashes one header value. A null, empty or whitespace value is <see cref="HeaderHashState.Absent"/>.</summary>
    public HeaderHash Hash(string headerName, string? rawValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headerName);
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return HeaderHash.Absent;
        }

        if (_key is null)
        {
            if (Interlocked.Exchange(ref _warned, 1) == 0)
            {
                // The header NAME only; the value is never logged (NFR-02).
                _logger.LogWarning(
                    "HeaderHasher: {Outcome} — no usable key at {ConfigKey}; {HeaderName} is not recorded on run rows.",
                    "header_hash_key_missing", KeyConfigKey, headerName);
            }

            return HeaderHash.Unavailable;
        }

        var input = Encoding.UTF8.GetBytes(headerName.ToLowerInvariant() + "\n" + rawValue.Trim());
        var mac = HMACSHA256.HashData(_key, input);
        return new HeaderHash(HeaderHashState.Hashed, HashPrefix + Convert.ToHexStringLower(mac));
    }

    private static string? Read(IHeaderDictionary headers, string name) =>
        headers.TryGetValue(name, out StringValues values) && !StringValues.IsNullOrEmpty(values) ? values.ToString() : null;

    /// <summary>Base64 key bytes, or null when the value is missing or not base64 (no raw-text fallback: a weak key is no key).</summary>
    private static byte[]? DecodeKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(value.Trim());
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
