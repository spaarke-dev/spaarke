using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Memory;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// A pin without a matter goes into no prompt: <see cref="ContextBinder"/> is the only code that puts pins in a prompt, and it reads
/// them by matter. The server files that use the pin repository, the recall of pins and the composed memory are listed here with a
/// reason each, and <see cref="ContextBinder"/> calls only <see cref="IPinnedContextRepository.GetByMatterAsync"/>. A new use is a
/// decision about what a prompt contains. What is stored is guarded by <see cref="SavedTextWriterGuardTests"/>.
/// </summary>
/// <remarks>The files are found by their source, without line comments; the calls are read from the compiled method bodies.</remarks>
public sealed partial class PinnedContextReaderGuardTests
{
    private const string Bff = "src/server/api/Sprk.Bff.Api/";
    private const string Repository = nameof(IPinnedContextRepository);
    private const string Recall = nameof(IPinnedContextRecallService);
    private const string Composition = nameof(IMemoryCompositionService);

    private static readonly Dictionary<(string File, string Type), string> Uses = new()
    {
        [("Api/Memory/MemoryGovernanceEndpoints.cs", Repository)] = "erases the pins of the user who asks; no prompt",
        [("Api/Memory/PinnedMemoryEndpoints.cs", Repository)] = "the user lists and edits their own pins on the page; no prompt",
        [("Infrastructure/DI/AnalysisServicesModule.cs", Repository)] = "registration",
        [("Infrastructure/DI/AnalysisServicesModule.cs", Recall)] = "registration",
        [("Infrastructure/DI/AnalysisServicesModule.cs", Composition)] = "registration; no other file takes the service",
        [("Services/Ai/Context/ContextBinder.cs", Repository)] = "puts the pins of the matter of the turn in the prompt",
        [("Services/Ai/Handlers/ManagePinnedContextHandler.cs", Repository)] = "a chat tool that creates and deletes a pin of the user",
        [("Services/Ai/Memory/IMemoryCompositionService.cs", Composition)] = "declaration",
        [("Services/Ai/Memory/IPinnedContextRecallService.cs", Recall)] = "declaration",
        [("Services/Ai/Memory/IPinnedContextRepository.cs", Repository)] = "declaration",
        [("Services/Ai/Memory/MemoryCompositionService.cs", Composition)] = "implementation",
        [("Services/Ai/Memory/MemoryCompositionService.cs", Recall)] = "composes the recalled pins; only for a caller of the composition",
        [("Services/Ai/Memory/MemoryCompositionService.cs", Repository)] = "composes the pins; only for a caller of the composition",
        [("Services/Ai/Memory/PinnedContextRecallService.cs", Recall)] = "implementation",
        [("Services/Ai/Memory/PinnedContextRecallService.cs", Repository)] = "ranks the pins; only for a caller of the recall",
        [("Services/Ai/Memory/PinnedContextRepository.cs", Repository)] = "implementation",
    };

    [Fact(DisplayName = "Every server file that uses pins, their recall or the composed memory is listed, and no entry is stale")]
    public void EveryUseIsListed()
    {
        var found = SourceScan.ServerSourceFiles()
            .SelectMany(file => TypesUsed(SourceScan.ReadLines(file)).Select(type => $"{SourceScan.Relative(file).Replace('\\', '/')}: {type}"))
            .Order(StringComparer.Ordinal);

        Assert.Equal(Uses.Keys.Select(u => $"{Bff}{u.File}: {u.Type}").Order(StringComparer.Ordinal), found);
        Assert.All(Uses.Values, reason => Assert.NotEmpty(reason));
    }

    [Fact(DisplayName = "The context binder reads pins by matter, and in no other way")]
    public void TheContextBinder_ReadsPinsByMatter() =>
        Assert.Equal([nameof(IPinnedContextRepository.GetByMatterAsync)], PinCalls(typeof(ContextBinder)));

    [Theory(DisplayName = "The scan finds a use in code, and not in a comment or in a longer name")]
    [InlineData("    private readonly IPinnedContextRepository? _pins;", Repository)]
    [InlineData("    services.GetRequiredService<Memory.IPinnedContextRecallService>();", Recall)]
    [InlineData("    IMemoryCompositionService memory, // the memory", Composition)]
    [InlineData("    /// <see cref=\"IPinnedContextRepository\"/>", null)]
    [InlineData("    var x = 1; // not IMemoryCompositionService", null)]
    [InlineData("    IPinnedContextRepositoryOptions options,", null)]
    public void FileControls(string line, string? type) => Assert.Equal(type is null ? [] : [type], TypesUsed([line]));

    [Fact(DisplayName = "The scan finds every call on the pin repository, also in a lambda, and no call on another type")]
    public void CallControls()
    {
        Assert.Equal(
            [nameof(IPinnedContextRepository.GetByMatterAsync), nameof(IPinnedContextRepository.GetByUserAsync)],
            PinCalls(typeof(PinnedContextReaderControls.ReadsByUserToo)));
        Assert.Empty(PinCalls(typeof(PinnedContextReaderControls.ReadsAnotherStore)));
    }

    private static IEnumerable<string> TypesUsed(IEnumerable<string> lines) =>
        PinTypes().Matches(SourceScan.CodeText(lines)).Select(m => m.Value).Distinct();

    private static IEnumerable<string> PinCalls(Type caller) =>
        IlCallScan.MethodReferences(IlCallScan.WithNested(caller))
            .Where(r => r.Target.DeclaringType is { } type && typeof(IPinnedContextRepository).IsAssignableFrom(type))
            .Select(r => r.Target.Name).Distinct().Order(StringComparer.Ordinal);

    [GeneratedRegex(@"\b(?:IPinnedContextRepository|IPinnedContextRecallService|IMemoryCompositionService)\b")]
    private static partial Regex PinTypes();
}

/// <summary>Controls for <see cref="PinnedContextReaderGuardTests"/>; never called.</summary>
internal static class PinnedContextReaderControls
{
    internal sealed class ReadsByUserToo(IPinnedContextRepository pins)
    {
        internal async Task ByMatterAsync() => await pins.GetByMatterAsync("t", "m", default);

        internal Func<Task> ByUserInLambda() => async () => await pins.GetByUserAsync("t", "u", default);
    }

    internal sealed class ReadsAnotherStore(IMemoryItemStore store)
    {
        internal async Task ReadAsync() => await store.GetForUserAsync("u");
    }
}
