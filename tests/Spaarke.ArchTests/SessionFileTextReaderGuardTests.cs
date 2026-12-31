using Mono.Cecil;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The text of a session file reaches a model only through a reader that asks <c>SessionFileTextCheck</c> first. Every type
/// that reads <c>ChatSessionFile.ExtractedText</c> or what was made from it, reads a stored file again, or searches the passages
/// of a session is listed here. Same IL scan as <see cref="BillingRuleDefinitionCallerGuardTests"/>.
/// </summary>
public sealed class SessionFileTextReaderGuardTests
{
    private const string Check = "Sprk.Bff.Api.Services.Ai.Sessions.SessionFileTextCheck";
    private const string File = "Sprk.Bff.Api.Models.Ai.Chat.ChatSessionFile";
    private const string Rehydration = "Sprk.Bff.Api.Services.Ai.Sessions.SessionFileRehydrationService";
    private const string StoredFiles = "Sprk.Bff.Api.Services.Ai.Sessions.SessionFileBlobStore";
    private const string SearchOptions = "Sprk.Bff.Api.Services.Ai.RagSearchOptions";

    /// <summary>Gives the text to a model: must ask the check.</summary>
    private static readonly string[] Readers =
    [
        "Sprk.Bff.Api.Services.Ai.Handlers.RecallSessionFileHandler",
        "Sprk.Bff.Api.Services.Ai.LinearConsumers.SessionFileTextSource",
    ];

    /// <summary>Stores or checks the text.</summary>
    private static readonly string[] Others =
    [
        "Sprk.Bff.Api.Api.Ai.ChatDocumentEndpoints",
        "Sprk.Bff.Api.Services.Ai.Sessions.SessionPersistenceService",
        Check,
    ];

    [Fact(DisplayName = "Every reader of session-file text is listed, and no entry is stale")]
    public void EveryReaderIsListed()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

        var readers = module.Types.Where(t => t.FullName is not (File or Rehydration or StoredFiles or SearchOptions) && Uses(t, IsTextRead))
            .Select(t => t.FullName).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(Readers.Concat(Others).Order(StringComparer.Ordinal), readers);
    }

    [Fact(DisplayName = "Every reader that gives session-file text to a model asks the check")]
    public void EveryReaderAsksTheCheck()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

        Assert.All(Readers, name => Assert.True(Uses(module.GetType(name), IsCheckCall), name));
    }

    [Theory(DisplayName = "The scan finds each way to read, also in a lambda, and nothing in a type without one")]
    [InlineData(typeof(SessionFileTextReaderControls.EntryText), true)]
    [InlineData(typeof(SessionFileTextReaderControls.Passages), true)]
    [InlineData(typeof(SessionFileTextReaderControls.StoredText), true)]
    [InlineData(typeof(SessionFileTextReaderControls.NoRead), false)]
    public void Controls(Type control, bool reads)
    {
        using var module = ModuleDefinition.ReadModule(control.Assembly.Location);
        var type = module.GetType(control.FullName!.Replace('+', '/'));

        Assert.Equal(reads, Uses(type, IsTextRead));
        Assert.False(Uses(type, IsCheckCall));
    }

    private static bool IsTextRead(MethodReference m) => (m.DeclaringType.FullName, m.Name)
        is (File, "get_ExtractedText" or "get_SummaryText" or "get_Sections" or "get_TableMetadata" or "get_Citations")
        or (Rehydration, "RehydrateAsync" or "ReadStoredTextAsync")
        or (StoredFiles, "ReadAsync")
        or (SearchOptions, "set_SessionId");

    private static bool IsCheckCall(MethodReference m) => m.DeclaringType.FullName == Check && m.Name == "EnsureCheckedAsync";

    private static bool Uses(TypeDefinition type, Func<MethodReference, bool> match) =>
        type.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions).Any(i => i.Operand is MethodReference m && match(m))
        || type.NestedTypes.Any(t => Uses(t, match));
}

/// <summary>Controls for <see cref="SessionFileTextReaderGuardTests"/>; never called.</summary>
internal static class SessionFileTextReaderControls
{
    internal static class EntryText
    {
        internal static List<string?> Read(IReadOnlyList<Sprk.Bff.Api.Models.Ai.Chat.ChatSessionFile> files) =>
            files.Select(f => f.ExtractedText).ToList();
    }

    internal static class Passages
    {
        internal static object Read(string sessionId) =>
            new Sprk.Bff.Api.Services.Ai.RagSearchOptions { TenantId = "t", SessionId = sessionId };
    }

    internal static class StoredText
    {
        internal static Task Read(
            Sprk.Bff.Api.Services.Ai.Sessions.SessionFileRehydrationService service, Sprk.Bff.Api.Models.Ai.Chat.ChatSessionFile file) =>
            service.RehydrateAsync("t", "s", file, (_, _) => Task.FromResult(Sprk.Bff.Api.Services.Ai.Sessions.SessionFileUse.Allowed), null);
    }

    internal static class NoRead
    {
        internal static string Read(Sprk.Bff.Api.Models.Ai.Chat.ChatSessionFile file) => file.FileName;
    }
}
