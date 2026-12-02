using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Models.Ai.SemanticSearch;

/// <summary>
/// Options for semantic search pagination and behavior.
/// </summary>
public sealed record SearchOptions
{
    /// <summary>Largest accepted <see cref="Offset"/>. A next page that would start beyond it is not offered.</summary>
    public const int MaxOffset = 1000;

    /// <summary>Largest accepted <see cref="Limit"/>.</summary>
    public const int MaxLimit = 50;

    /// <summary>
    /// Maximum number of results to return. Range: 1-50, default: 20.
    /// </summary>
    [Range(1, MaxLimit, ErrorMessage = "Limit must be between 1 and 50")]
    [JsonPropertyName("limit")]
    public int Limit { get; init; } = 20;

    /// <summary>
    /// Where to start in the index, for pagination. Range: 0-1000, default: 0. To continue a search within a record or
    /// a document set, send the previous response's <c>metadata.nextOffset</c>, not the number of results already
    /// shown. A cross-record search (<c>scope=all</c>) does not take an offset: leave it 0 and send <see cref="Cursor"/>.
    /// </summary>
    [Range(0, MaxOffset, ErrorMessage = "Offset must be between 0 and 1000")]
    [JsonPropertyName("offset")]
    public int Offset { get; init; } = 0;

    /// <summary>
    /// To continue a cross-record search (<c>scope=all</c>): the previous response's <c>metadata.nextCursor</c>, sent
    /// back unchanged with the same query, scope and filters. Null for the first page (GitHub #3422).
    /// </summary>
    [JsonPropertyName("cursor")]
    public string? Cursor { get; init; }

    /// <summary>
    /// Whether to include highlighted text snippets in results.
    /// </summary>
    [JsonPropertyName("includeHighlights")]
    public bool IncludeHighlights { get; init; } = true;

    /// <summary>
    /// Hybrid search mode: "rrf" (default), "vectorOnly", or "keywordOnly".
    /// </summary>
    [JsonPropertyName("hybridMode")]
    public string HybridMode { get; init; } = HybridSearchMode.Rrf;

    /// <summary>
    /// Minimum combined relevance score (0.0-1.0). Results below this threshold are
    /// excluded server-side BEFORE the count is reported, so the UI's "X documents found"
    /// matches what's actually shown. Ignored when <c>AssociatedOnly=true</c> on the
    /// request (Dataverse-direct results don't have a score). Default 0.0 (no filter).
    /// </summary>
    [Range(0.0, 1.0, ErrorMessage = "MinScore must be between 0.0 and 1.0")]
    [JsonPropertyName("minScore")]
    public double MinScore { get; init; } = 0.0;
}

/// <summary>
/// Valid hybrid search mode values.
/// </summary>
public static class HybridSearchMode
{
    /// <summary>
    /// RRF (Reciprocal Rank Fusion) - combines vector and keyword search (default).
    /// </summary>
    public const string Rrf = "rrf";

    /// <summary>
    /// Vector-only search - uses embeddings, no keyword matching.
    /// </summary>
    public const string VectorOnly = "vectorOnly";

    /// <summary>
    /// Keyword-only search - uses BM25, no embeddings.
    /// </summary>
    public const string KeywordOnly = "keywordOnly";

    /// <summary>All valid mode values.</summary>
    public static readonly string[] ValidModes = [Rrf, VectorOnly, KeywordOnly];

    /// <summary>Checks if the mode is valid.</summary>
    public static bool IsValid(string? mode) =>
        !string.IsNullOrWhiteSpace(mode) && ValidModes.Contains(mode.ToLowerInvariant());

    /// <summary>Checks if the mode requires an embedding (query text).</summary>
    public static bool RequiresEmbedding(string? mode) =>
        mode?.ToLowerInvariant() != KeywordOnly;
}
