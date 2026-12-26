namespace Sprk.Bff.Api.Services.Ai;

/// <summary>One token of a completion: its exact bytes and its natural-log probability.</summary>
public readonly record struct CompletionToken(ReadOnlyMemory<byte> Utf8, double LogProbability);

/// <summary>A structured completion with its tokens in order; <paramref name="Tokens"/> is empty when the model gave no probabilities.</summary>
public sealed record StructuredCompletion(string Json, IReadOnlyList<CompletionToken> Tokens);
