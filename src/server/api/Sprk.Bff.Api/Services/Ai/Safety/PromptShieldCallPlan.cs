namespace Sprk.Bff.Api.Services.Ai.Safety;

/// <summary>
/// Divides the text of one scan over calls that Prompt Shields accepts. Nothing of the text is left out, and pieces of a long
/// text overlap, so that an instruction of up to <see cref="OverlapChars"/> characters is in one piece whole wherever it lies.
/// </summary>
/// <remarks>
/// Limits of the API (service limits, "Prompt Shields API"): 10,000 characters for the prompt, and separately at most five documents
/// with 10,000 characters in total. The service counts UTF-16 units, as <see cref="string.Length"/> does.
/// Not <c>ITextChunkingService</c>: that one cuts for search quality, this one for exact limits, and never inside a surrogate pair.
/// </remarks>
internal static class PromptShieldCallPlan
{
    internal const int MaxChars = 10_000;
    internal const int MaxDocumentsPerCall = 5;
    internal const int OverlapChars = 1_000;

    /// <summary>A piece of <see cref="PromptShieldRequest.Documents"/>[<paramref name="DocumentIndex"/>].</summary>
    internal readonly record struct DocumentPiece(int DocumentIndex, string Text);

    /// <summary>One call. An empty prompt means that this call carries documents only.</summary>
    internal sealed record Call(string Prompt, IReadOnlyList<DocumentPiece> Documents);

    internal static IReadOnlyList<Call> Build(PromptShieldRequest request)
    {
        var prompts = Split(request.UserMessage);
        var batches = PackDocuments(request.Documents ?? []);

        return Enumerable.Range(0, Math.Max(prompts.Count, batches.Count))
            .Select(i => new Call(
                i < prompts.Count ? prompts[i] : string.Empty,
                i < batches.Count ? batches[i] : []))
            .ToList();
    }

    internal static IReadOnlyList<string> Split(string text)
    {
        if (text.Length <= MaxChars)
        {
            return [text];
        }

        var pieces = new List<string>();
        var start = 0;
        while (true)
        {
            var end = Math.Min(start + MaxChars, text.Length);
            if (end < text.Length && char.IsHighSurrogate(text[end - 1]))
            {
                end--; // never cut a character in two
            }

            pieces.Add(text[start..end]);
            if (end == text.Length)
            {
                return pieces;
            }

            start = end - OverlapChars;
            if (char.IsLowSurrogate(text[start]))
            {
                start--;
            }
        }
    }

    private static List<List<DocumentPiece>> PackDocuments(IReadOnlyList<string> documents)
    {
        var batches = new List<List<DocumentPiece>>();
        var charsInLast = 0;

        for (var i = 0; i < documents.Count; i++)
        {
            foreach (var text in Split(documents[i]))
            {
                if (text.Length == 0)
                {
                    continue;
                }

                if (batches.Count == 0
                    || batches[^1].Count == MaxDocumentsPerCall
                    || charsInLast + text.Length > MaxChars)
                {
                    batches.Add([]);
                    charsInLast = 0;
                }

                batches[^1].Add(new DocumentPiece(i, text));
                charsInLast += text.Length;
            }
        }

        return batches;
    }
}
