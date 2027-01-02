using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Sessions;

namespace Sprk.Bff.Api.Services.Ai.Chat;

/// <summary>
/// The one filter between the stored messages of a conversation and the input of a model: it leaves out the messages of turns
/// that were not answered. Everything that builds model input from stored messages reads them through it.
/// Enforced by: <c>ChatMessageContentReaderGuardTests</c> (every reader of a stored message's text is listed there).
/// </summary>
public static class ModelHistory
{
    /// <summary>Key of the mark in <see cref="SessionMessage.Metadata"/>; written only when the message is marked.</summary>
    internal const string UnansweredMetadataKey = "unanswered";

    /// <summary>The messages that a model may get, in their order.</summary>
    public static IReadOnlyList<ChatMessage> ForModel(this IReadOnlyList<ChatMessage> messages) =>
        messages.Any(m => m.Unanswered) ? messages.Where(m => !m.Unanswered).ToList() : messages;

    /// <inheritdoc cref="ForModel(IReadOnlyList{ChatMessage})"/>
    public static IReadOnlyList<SessionMessage> ForModel(this IReadOnlyList<SessionMessage> messages) =>
        messages.Any(IsUnanswered) ? messages.Where(m => !IsUnanswered(m)).ToList() : messages;

    internal static bool IsUnanswered(SessionMessage message) =>
        message.Metadata?.GetValueOrDefault(UnansweredMetadataKey) == "true";
}
