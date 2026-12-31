using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.Safety;

namespace Sprk.Bff.Api.Services.Ai.Memory;

/// <summary>
/// The prompt check of a text that is saved to be part of later prompts. A text is saved only when the check passed it; while the
/// chat's prompt check is switched off (<see cref="PromptShieldChatMiddleware.IsChatPipelineEnabled"/>) every text may be saved.
/// </summary>
public sealed class SavedTextCheck(IConfiguration configuration, IPromptShieldService? shield)
{
    /// <summary>What the person is told of a refused text. The same for every text, without a reason.</summary>
    public const string RefusedDetail = "This text cannot be saved.";

    /// <summary>What the person is told when the check gave no full answer.</summary>
    public const string NoAnswerDetail = "This text could not be saved right now. Try again shortly.";

    /// <summary>Checks everything of the item that goes into a prompt. Never log the texts (ADR-015).</summary>
    public async Task<SavedTextUse> CheckAsync(string title, string content, CancellationToken cancellationToken)
    {
        if (!PromptShieldChatMiddleware.IsChatPipelineEnabled(configuration))
        {
            return SavedTextUse.Allowed;
        }

        if (shield is null)
        {
            return SavedTextUse.NoAnswer;
        }

        // Sent as a document, not as a typed message: it gets the time limit of a stored text.
        var result = await shield.ScanAsync(new PromptShieldRequest(string.Empty, [$"{title}\n{content}"]), cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { IsBlocked: true } => SavedTextUse.Refused,
            { FailedOpen: false } => SavedTextUse.Allowed,
            _ => SavedTextUse.NoAnswer,
        };
    }
}

/// <summary>Whether a text may be saved.</summary>
public enum SavedTextUse
{
    /// <summary>The check gave no answer, or not one for the whole text: the text is not saved now.</summary>
    NoAnswer = 0,

    /// <summary>The text may be saved.</summary>
    Allowed,

    /// <summary>The text is not saved.</summary>
    Refused,
}
