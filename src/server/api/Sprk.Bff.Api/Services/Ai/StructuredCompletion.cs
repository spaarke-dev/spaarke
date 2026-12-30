namespace Sprk.Bff.Api.Services.Ai;

/// <summary>One token of a completion: its exact bytes and its natural-log probability.</summary>
public readonly record struct CompletionToken(ReadOnlyMemory<byte> Utf8, double LogProbability);

/// <summary>
/// A structured completion with its tokens in order; <paramref name="Tokens"/> is empty when the model gave no probabilities.
/// <paramref name="Model"/> is the model and version the service says answered (such as gpt-4.1-mini-2025-04-14), not the deployment's name; null when
/// it gave none.
/// </summary>
public sealed record StructuredCompletion(string Json, IReadOnlyList<CompletionToken> Tokens, string? Model = null);
