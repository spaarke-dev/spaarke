using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Xunit;
using ChatMessage = Sprk.Bff.Api.Models.Ai.Chat.ChatMessage;

namespace Sprk.Bff.Api.Tests.Domain.Ai;

/// <summary>
/// Everything that builds model input from stored messages leaves out the messages of turns that were not answered. The chat
/// history itself is covered through the endpoint (<c>ChatUnansweredTurnContractTests</c>).
/// </summary>
public sealed class ModelHistoryTests
{
    private const string Kept = "a question that was answered";
    private const string LeftOut = "a message of a turn that was not answered";

    [Fact]
    public void ForModel_LeavesOutMarkedMessages_AndKeepsTheOrder()
    {
        ChatMessage[] messages = [Message("1"), Message("2", unanswered: true), Message("3"), Message("4", unanswered: true)];

        messages.ForModel().Select(m => m.Content).Should().Equal("1", "3");
    }

    [Fact]
    public void CompressionInput_HasNoMarkedMessage()
    {
        var text = SummarizationCompressionService.FormatMessagesForLlm([Message(Kept), Message(LeftOut, unanswered: true)]);

        text.Should().Contain(Kept).And.NotContain(LeftOut);
    }

    [Fact]
    public void RestoredContext_HasNoMarkedMessage()
    {
        var session = new StoredSession { Messages = [Stored(Kept), Stored(LeftOut, unanswered: true)] };

        var (context, _) = SessionRestoreService.ReconstructContext(session);

        context.Should().Contain(Kept).And.NotContain(LeftOut);
    }

    [Fact]
    public async Task SummaryInput_HasNoMarkedMessage()
    {
        var sent = new List<string>();
        var model = new Mock<IChatClient>();
        model
            .Setup(c => c.GetResponseAsync(
                It.IsAny<IEnumerable<Microsoft.Extensions.AI.ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, ChatOptions? _, CancellationToken _) =>
                sent.AddRange(messages.Select(m => m.Text)))
            .ReturnsAsync(new ChatResponse(new Microsoft.Extensions.AI.ChatMessage(ChatRole.Assistant, "NARRATIVE_SUMMARY:\nok")));
        var service = new SessionSummarizationService(model.Object, NullLogger<SessionSummarizationService>.Instance);

        await service.SummarizeAsync([Stored(Kept), Stored(LeftOut, unanswered: true)]);

        string.Join("\n", sent).Should().Contain(Kept).And.NotContain(LeftOut);
    }

    private static ChatMessage Message(string text, bool unanswered = false) =>
        new(Guid.NewGuid().ToString("N"), "session", ChatMessageRole.User, text, 0, DateTimeOffset.UtcNow, Unanswered: unanswered);

    private static SessionMessage Stored(string text, bool unanswered = false) => new()
    {
        Role = "user",
        Content = text,
        Metadata = unanswered ? new() { [ModelHistory.UnansweredMetadataKey] = "true" } : [],
    };
}
