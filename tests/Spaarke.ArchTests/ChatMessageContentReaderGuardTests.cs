using Mono.Cecil;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Every type of <c>Sprk.Bff.Api</c> that reads the text of a stored chat message (<c>ChatMessage.Content</c> or
/// <c>SessionMessage.Content</c>) is listed here with what it does with it. One that builds model input reads the messages
/// through <c>ModelHistory.ForModel</c>, which leaves out the turns that were not answered. Same IL scan as
/// <see cref="BillingRuleDefinitionCallerGuardTests"/>.
/// </summary>
public sealed class ChatMessageContentReaderGuardTests
{
    private const string Filter = "Sprk.Bff.Api.Services.Ai.Chat.ModelHistory";

    private static readonly HashSet<string> MessageTypes = new(StringComparer.Ordinal)
    {
        "Sprk.Bff.Api.Models.Ai.Chat.ChatMessage",
        "Sprk.Bff.Api.Services.Ai.Sessions.SessionMessage",
    };

    /// <summary>Builds model input (or a summary that can become it): must use the filter.</summary>
    private static readonly HashSet<string> ModelInput = new(StringComparer.Ordinal)
    {
        "Sprk.Bff.Api.Api.Ai.ChatEndpoints",
        "Sprk.Bff.Api.Services.Ai.Chat.ChatHistoryManager",
        "Sprk.Bff.Api.Services.Ai.Memory.ConversationPinText",
        "Sprk.Bff.Api.Services.Ai.Memory.MemoryCompositionService",
        "Sprk.Bff.Api.Services.Ai.Memory.SummarizationCompressionService",
        "Sprk.Bff.Api.Services.Ai.Sessions.SessionRestoreService",
        "Sprk.Bff.Api.Services.Ai.Sessions.SessionSummarizationService",
    };

    /// <summary>Stores, shows or compares the text; no model gets it from here.</summary>
    private static readonly HashSet<string> NoModelInput = new(StringComparer.Ordinal)
    {
        "Sprk.Bff.Api.Services.Ai.Chat.ChatDataverseRepository",
        "Sprk.Bff.Api.Services.Ai.Chat.ChatSessionManager",
        "Sprk.Bff.Api.Services.Ai.Safety.CrossMatter.ConversationHistorySanitizer",
        "Sprk.Bff.Api.Services.Ai.Safety.CrossMatter.MatterContextDetector",
    };

    [Fact(DisplayName = "Every reader of a stored chat message's text is listed, and no entry is stale")]
    public void EveryReaderIsListed()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

        var readers = CallersOf(module, IsContentRead);

        var listed = ModelInput.Concat(NoModelInput).Order(StringComparer.Ordinal).ToList();
        Assert.True(listed.SequenceEqual(readers.Order(StringComparer.Ordinal)),
            "Readers that are not listed: " + string.Join(", ", readers.Except(listed)) +
            ". Listed but no longer readers: " + string.Join(", ", listed.Except(readers)) +
            ". Model input from stored messages is built through ModelHistory.ForModel; list the reader in the right set.");
    }

    [Fact(DisplayName = "Every type that builds model input from stored chat messages uses the shared filter")]
    public void EveryModelInputReaderUsesTheFilter()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

        var users = CallersOf(module, IsFilterCall);

        Assert.Empty(ModelInput.Except(users));
    }

    [Theory(DisplayName = "The scan finds a direct read, one in a lambda and the filter, and nothing in a type without them")]
    [InlineData(typeof(ChatMessageReaderControls.Direct), true, false)]
    [InlineData(typeof(ChatMessageReaderControls.InLambda), true, true)]
    [InlineData(typeof(ChatMessageReaderControls.NoRead), false, false)]
    public void Controls(Type control, bool reads, bool filters)
    {
        using var module = ModuleDefinition.ReadModule(control.Assembly.Location);
        var type = module.GetType(control.FullName!.Replace('+', '/'));

        Assert.Equal(reads, Uses(type, IsContentRead));
        Assert.Equal(filters, Uses(type, IsFilterCall));
    }

    private static bool IsContentRead(MethodReference m) => m.Name == "get_Content" && MessageTypes.Contains(m.DeclaringType.FullName);

    private static bool IsFilterCall(MethodReference m) => m.Name == "ForModel" && m.DeclaringType.FullName == Filter;

    /// <summary>The top-level types that use such a method; the message types themselves (generated record members) are left out.</summary>
    private static List<string> CallersOf(ModuleDefinition module, Func<MethodReference, bool> match) =>
        module.Types.Where(t => !MessageTypes.Contains(t.FullName) && Uses(t, match)).Select(t => t.FullName).ToList();

    private static bool Uses(TypeDefinition type, Func<MethodReference, bool> match) =>
        type.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions).Any(i => i.Operand is MethodReference m && match(m))
        || type.NestedTypes.Any(t => Uses(t, match));
}

/// <summary>Controls for <see cref="ChatMessageContentReaderGuardTests"/>; never called.</summary>
internal static class ChatMessageReaderControls
{
    internal static class Direct
    {
        internal static string Read(Sprk.Bff.Api.Services.Ai.Sessions.SessionMessage message) => message.Content;
    }

    internal static class InLambda
    {
        internal static List<string> Read(IReadOnlyList<Sprk.Bff.Api.Models.Ai.Chat.ChatMessage> messages) =>
            Sprk.Bff.Api.Services.Ai.Chat.ModelHistory.ForModel(messages).Select(m => m.Content).ToList();
    }

    internal static class NoRead
    {
        internal static int Read(Sprk.Bff.Api.Models.Ai.Chat.ChatMessage message) => message.TokenCount;
    }
}
