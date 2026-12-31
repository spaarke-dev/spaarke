using FluentAssertions;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Memory;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Memory;

/// <summary>The text of a conversation as it is saved on a matter.</summary>
public class ConversationPinTextTests
{
    private static ChatMessage Message(ChatMessageRole role, string text, bool unanswered = false) =>
        new("m", "s", role, text, 1, DateTimeOffset.UnixEpoch, Unanswered: unanswered);

    [Fact]
    public void From_TakesOnlyWhatThePersonAndTheAssistantWroteInAnsweredTurns() =>
        ConversationPinText.From([
            Message(ChatMessageRole.System, "system"),
            Message(ChatMessageRole.User, "one"),
            Message(ChatMessageRole.Assistant, "two"),
            Message(ChatMessageRole.Assistant, "  "),
            Message(ChatMessageRole.User, "three", unanswered: true),
        ]).Should().Be("U: one\nA: two");

    [Fact]
    public void From_CutsEachMessageAndTheWhole()
    {
        var one = ConversationPinText.From([Message(ChatMessageRole.User, new string('x', 201))]);
        var many = ConversationPinText.From(Enumerable.Repeat(Message(ChatMessageRole.User, new string('x', 300)), 20).ToList());

        one.Should().Be("U: " + new string('x', 200) + "…");
        many.Length.Should().Be(PinnedContextRepository.MaxContentLength);
    }

    [Fact]
    public void From_NeverCutsACharacterInHalf()
    {
        var text = ConversationPinText.From([Message(ChatMessageRole.User, new string('x', 199) + "😀 and more")]);

        text.Should().Be("U: " + new string('x', 199) + "…");
    }

    [Fact]
    public void From_NothingToSave_IsEmpty() => ConversationPinText.From([]).Should().BeEmpty();
}
