// specialist-legal-agents-contracts-r2 task 012 (FR-10, NFR-02).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: McpIdempotency (an unkeyed SHA-256 of request material) is the precedent this follows. It hashes an idempotency tuple,
//     not a header for a run record, so it has no API to reuse here.
//   Extension: none worth it; this is one SHA-256 call with a fixed input shape and a version prefix.
//   Cost of doing nothing: a run row would store the raw X-Microsoft-AI-* values (NFR-02 forbids it) or no run key at all (FR-10).
//
// No key (owner decision 2026-12-08): the stored hash is only ever compared for equality (same chat or not), which a plain hash does
// as well as a keyed one. A conversation id is an opaque Microsoft-issued value, so the hash cannot be reversed to it; someone who
// already holds the id could confirm a match, but they already hold the chat. A key would add a Key Vault secret, an app setting and a
// failure mode (no key: codes from Copilot chats never verify) for no behaviour the product uses.
//
// Placement Justification (.claude/constraints/bff-extensions.md): in the BFF next to its one writer (PlaybookRunRecordStore); it runs
// on the review request's own path. No package added.

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Primitives;

namespace Sprk.Bff.Api.Services.Ai.PlaybookRuns;

/// <summary>What became of one header: it was absent, or it was hashed.</summary>
public enum HeaderHashState
{
    /// <summary>The request did not carry the header (for example Cowork sends no agent id). Recorded as absent.</summary>
    Absent,

    /// <summary>The header was hashed; <see cref="HeaderHash.Value"/> holds the hash.</summary>
    Hashed,
}

/// <summary>The outcome of hashing one header. <see cref="Value"/> is a hash or null; it is never the raw header value.</summary>
public readonly record struct HeaderHash(HeaderHashState State, string? Value)
{
    /// <summary>The header was absent.</summary>
    public static HeaderHash Absent { get; } = new(HeaderHashState.Absent, null);

    /// <summary>What a run row records: the hash, or nothing for an absent header.</summary>
    public string? RecordedValue => State == HeaderHashState.Hashed ? Value : null;
}

/// <summary>The two Microsoft AI headers of one request, hashed.</summary>
public sealed record AiRunHeaderHashes(HeaderHash Conversation, HeaderHash Agent)
{
    /// <summary>A request with neither header (a direct REST call).</summary>
    public static AiRunHeaderHashes None { get; } = new(HeaderHash.Absent, HeaderHash.Absent);
}

/// <summary>
/// Hashes of <c>X-Microsoft-AI-ConversationId</c> and <c>X-Microsoft-AI-AgentId</c> for run records (FR-10): the same value gives the
/// same hash on every instance and after every restart, and the raw value is never stored or logged (NFR-02). No configuration.
/// </summary>
/// <remarks>
/// <para><b>Format.</b> <c>h1:</c> + lowercase hex of SHA-256(lowercase header name + "\n" + trimmed value): 67 characters. The header
/// name is part of the input, so the same id sent in both headers gives two different hashes.</para>
/// </remarks>
public sealed class HeaderHasher
{
    /// <summary>The conversation header Microsoft 365 Copilot sends with each agent request.</summary>
    public const string ConversationIdHeader = "X-Microsoft-AI-ConversationId";

    /// <summary>The agent header; Cowork does not send it.</summary>
    public const string AgentIdHeader = "X-Microsoft-AI-AgentId";

    /// <summary>Version prefix of every hash, so a later scheme can be told apart.</summary>
    public const string HashPrefix = "h1:";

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

        var input = Encoding.UTF8.GetBytes(headerName.ToLowerInvariant() + "\n" + rawValue.Trim());
        return new HeaderHash(HeaderHashState.Hashed, HashPrefix + Convert.ToHexStringLower(SHA256.HashData(input)));
    }

    private static string? Read(IHeaderDictionary headers, string name) =>
        headers.TryGetValue(name, out StringValues values) && !StringValues.IsNullOrEmpty(values) ? values.ToString() : null;
}
