namespace Sprk.Bff.Api.Services.Ai.Handlers;

/// <summary>
/// The relevance of a retrieved chunk as a fraction in [0, 1], for anything shown as a percentage: the chat Search
/// Results widget and the "Relevance: NN%" line the chat tools give the model (GitHub #3863).
/// </summary>
/// <remarks>
/// <see cref="RagSearchResult.Score"/> holds the Azure AI Search semantic reranker score when there is one, and that
/// score runs 0–4, so formatting it as a percentage showed values such as "283%". With a reranker score it is divided by
/// 4; without one the raw search score is used. That raw score is a small fusion score (about 0.01–0.03), not a
/// calibrated percentage, but it only occurs when semantic ranking did not run.
/// </remarks>
internal static class RagRelevance
{
    /// <summary>The chunk's relevance in [0, 1].</summary>
    public static double Of(RagSearchResult result) =>
        result.SemanticScore is { } semantic
            ? Math.Clamp(semantic / 4.0, 0, 1)
            : Math.Clamp(result.Score, 0, 1);
}
