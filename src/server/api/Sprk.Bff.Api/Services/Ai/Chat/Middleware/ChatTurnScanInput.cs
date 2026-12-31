using Sprk.Bff.Api.Services.Ai.Safety;

namespace Sprk.Bff.Api.Services.Ai.Chat.Middleware;

/// <summary>
/// The parts of a turn's composed message, for <see cref="PromptShieldChatMiddleware"/>: what the person typed is scanned as the
/// prompt, everything else that was joined to it as documents.
/// </summary>
/// <param name="ComposedMessage">
/// The message as the agent gets it. The parts are used only for exactly this message; any other one is scanned whole, as the prompt.
/// </param>
/// <param name="TypedMessage">What the person typed.</param>
/// <param name="Documents">
/// Everything else in <paramref name="ComposedMessage"/> that did not come from our own code; the attached files come first, in the
/// order of <paramref name="FileNames"/>. Never logged (ADR-015).
/// </param>
public sealed record ChatTurnScanInput(string ComposedMessage, string TypedMessage, IReadOnlyList<string> Documents)
{
    /// <summary>The names of the attached files whose text is in <see cref="ComposedMessage"/>.</summary>
    public IReadOnlyList<string> FileNames { get; init; } = [];

    /// <summary>The attached files whose text was left out of <see cref="ComposedMessage"/>, which says so.</summary>
    public IReadOnlyList<LeftOutFile> LeftOutFiles { get; init; } = [];

    /// <summary>Composes the same turn again without the text of the files with these places in <see cref="FileNames"/>.</summary>
    public Func<IReadOnlySet<int>, ChatTurnScanInput>? Without { get; init; }

    /// <summary>
    /// The turn with less attached text, for a message that could not be scanned in full: first without the longest files, as many
    /// as it takes for the rest to fit in one scan, then without any file. Each one is scanned by itself before it is used.
    /// </summary>
    public IEnumerable<ChatTurnScanInput> WithFewerFiles()
    {
        if (Without is null || FileNames.Count == 0)
        {
            yield break;
        }

        var leftOut = new HashSet<int>();
        foreach (var longest in Enumerable.Range(0, FileNames.Count).OrderByDescending(i => Documents[i].Length))
        {
            var rest = Without(leftOut);
            if (FitsOneScan(rest.TypedMessage, rest.Documents))
            {
                break;
            }

            leftOut.Add(longest);
        }

        if (leftOut.Count > 0 && leftOut.Count < FileNames.Count)
        {
            yield return Without(leftOut);
        }

        yield return Without(Enumerable.Range(0, FileNames.Count).ToHashSet());
    }

    /// <summary>Whether one scan reaches all of this.</summary>
    public static bool FitsOneScan(string typedMessage, IReadOnlyList<string> documents) =>
        PromptShieldCallPlan.Build(new PromptShieldRequest(typedMessage, documents)).Count <= PromptShieldService.MaxCalls;
}

/// <summary>An attached file whose text was left out.</summary>
/// <param name="Name">Its name.</param>
/// <param name="FitsAlone">Its text fits in a scan with the typed message alone: it was too long only together with the rest.</param>
public sealed record LeftOutFile(string Name, bool FitsAlone);
