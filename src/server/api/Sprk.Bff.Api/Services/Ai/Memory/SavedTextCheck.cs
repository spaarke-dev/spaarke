using Sprk.Bff.Api.Services.Ai.Safety;

namespace Sprk.Bff.Api.Services.Ai.Memory;

/// <summary>
/// The prompt check of a text that is saved to be part of later prompts: <see cref="SentTextCheck"/> with the sentences for saving.
/// A text is saved only when the check allowed it.
/// </summary>
public sealed class SavedTextCheck(SentTextCheck check)
{
    /// <summary>What the person is told of a refused text. The same for every text, without a reason.</summary>
    public const string RefusedDetail = "This text cannot be saved.";

    /// <summary>What the person is told when the text was not checked in full.</summary>
    public const string NotInFullDetail = "This text is too long to be checked in full, so it was not saved. Use a shorter text.";

    /// <summary>What the person is told when the check gave no answer.</summary>
    public const string NoAnswerDetail = "This text could not be saved right now. Try again shortly.";

    /// <summary>The sentence for a text that is not saved.</summary>
    public static string DetailOf(SentTextUse use) => use switch
    {
        SentTextUse.Refused => RefusedDetail,
        SentTextUse.NotInFull => NotInFullDetail,
        SentTextUse.NoAnswer => NoAnswerDetail,
        _ => throw new ArgumentOutOfRangeException(nameof(use), use, null),
    };

    /// <summary>Checks everything of the item that goes into a prompt. Never log the texts (ADR-015).</summary>
    public Task<SentTextUse> CheckAsync(string title, string content, CancellationToken cancellationToken) =>
        check.CheckAsync(SentTextRoute.Saved, [title, content], cancellationToken);
}
