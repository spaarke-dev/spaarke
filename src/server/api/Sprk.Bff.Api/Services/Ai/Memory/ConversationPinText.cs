using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;

namespace Sprk.Bff.Api.Services.Ai.Memory;

/// <summary>
/// The text of a conversation as it is saved on a matter: what the person and the assistant wrote, from the stored messages that a
/// model may get (<see cref="ModelHistory"/>), each message and the whole cut to a fixed length.
/// </summary>
public static class ConversationPinText
{
    internal const int MaxMessageLength = 200;

    /// <summary>The text, or an empty string when the messages hold nothing to save.</summary>
    public static string From(IReadOnlyList<ChatMessage> messages)
    {
        var lines = messages.ForModel()
            .Where(m => m.Role is ChatMessageRole.User or ChatMessageRole.Assistant && !string.IsNullOrWhiteSpace(m.Content))
            .Select(m => (m.Role == ChatMessageRole.User ? "U: " : "A: ")
                + (m.Content.Length > MaxMessageLength ? Cut(m.Content, MaxMessageLength) + "…" : m.Content));
        return Cut(string.Join('\n', lines), PinnedContextRepository.MaxContentLength);
    }

    /// <summary>At most <paramref name="length"/> characters, never half of a surrogate pair.</summary>
    private static string Cut(string text, int length) =>
        text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
}
