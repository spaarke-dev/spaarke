using System.Text.RegularExpressions;
using Mono.Cecil;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Every method of <c>Sprk.Bff.Api</c> that stores a pin or a memory item is listed here, and each one puts the text through
/// <see cref="SavedTextCheck"/> itself. What is stored becomes part of later prompts. A new writer is a decision for the owner of
/// access control (projects/INDEX.md, unified-access-control-r2). Same IL scan as <see cref="ChatMessageContentReaderGuardTests"/>.
/// </summary>
public sealed partial class SavedTextWriterGuardTests
{
    private const string Memory = "Sprk.Bff.Api.Services.Ai.Memory.";
    private const string Pins = "Sprk.Bff.Api.Api.Memory.PinnedMemoryEndpoints";
    private const string Compose = "Sprk.Bff.Api.Services.Ai.PublicContracts.ComposeMemoryCapture";

    private static readonly string[] Writers =
    [
        "Sprk.Bff.Api.Api.Memory.MemoryGovernanceEndpoints.SeedUserMemoryAsync",
        Pins + ".CreatePinAsync",
        Pins + ".UpdatePinAsync",
        "Sprk.Bff.Api.Services.Ai.Handlers.ManagePinnedContextHandler.CreateAsync",
        "Sprk.Bff.Api.Services.Ai.Handlers.MemoryWriteHandler.ExecuteChatAsync",
        Compose + ".CaptureRecordInsightsAsync",
        "Sprk.Bff.Api.Services.Ai.PublicContracts.PreferenceMemoryCapture.CapturePreferenceAsync",
    ];

    /// <summary>Helpers that ask the check for a writer.</summary>
    private static readonly string[] CheckHelpers = [Pins + ".RefuseTextAsync", Compose + ".SelectAllowedAsync"];

    [Fact(DisplayName = "Every method that stores a pin or a memory item is listed, and no entry is stale")]
    public void EveryWriterIsListed()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

        Assert.Equal(Writers.Order(StringComparer.Ordinal), MethodsThat(module.Types, IsWrite));
    }

    [Fact(DisplayName = "Every method that stores a pin or a memory item puts the text through the check itself")]
    public void EveryWriterAsksTheCheck()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

        Assert.Empty(CheckHelpers.Except(MethodsThat(module.Types, IsCheck)));
        Assert.Empty(Writers.Except(MethodsThat(module.Types, m => IsCheck(m) || CheckHelpers.Contains(NameOf(m)))));
    }

    [Theory(DisplayName = "The scan finds a write and a check in a method, an async method and a lambda, and nothing else")]
    [InlineData("Unchecked", true, false)]
    [InlineData("Checked", true, true)]
    [InlineData("UpdateInLambda", true, false)]
    [InlineData("ReadsOnly", false, false)]
    public void Controls(string method, bool writes, bool checks)
    {
        using var module = ModuleDefinition.ReadModule(typeof(SavedTextWriterControls).Assembly.Location);
        TypeDefinition[] type = [module.GetType(typeof(SavedTextWriterControls).FullName)];
        var name = type[0].FullName + "." + method;

        Assert.Equal(writes, MethodsThat(type, IsWrite).Contains(name));
        Assert.Equal(checks, MethodsThat(type, IsCheck).Contains(name));
    }

    /// <summary>The interface methods and those of the classes behind them.</summary>
    private static bool IsWrite(MethodReference m) => m.DeclaringType.FullName switch
    {
        Memory + "IPinnedContextRepository" or Memory + "PinnedContextRepository" => m.Name is "CreateAsync" or "UpdateAsync",
        Memory + "IMemoryItemStore" or Memory + "MemoryItemStore" => m.Name == "UpsertAsync",
        _ => false,
    };

    private static bool IsCheck(MethodReference m) => m.DeclaringType.FullName == Memory + "SavedTextCheck" && m.Name == "CheckAsync";

    private static List<string> MethodsThat(IEnumerable<TypeDefinition> types, Func<MethodReference, bool> calls) =>
        types.SelectMany(AllMethods)
            .Where(m => m.HasBody && m.Body.Instructions.Any(i => i.Operand is MethodReference called && calls(called)))
            .Select(NameOf).Distinct().Order(StringComparer.Ordinal).ToList();

    internal static IEnumerable<MethodDefinition> AllMethods(TypeDefinition type) =>
        type.Methods.Concat(type.NestedTypes.SelectMany(AllMethods));

    /// <summary>The method as written: the body of an async method or a lambda carries the name of the method it is in.</summary>
    internal static string NameOf(MethodReference method)
    {
        var type = method.DeclaringType;
        var name = method.Name;
        while (type.DeclaringType is not null)
        {
            if (Written().Match(name) is not { Success: true })
            {
                name = type.Name;
            }

            type = type.DeclaringType;
        }

        return type.FullName + "." + (Written().Match(name) is { Success: true } match ? match.Groups[1].Value : name);
    }

    [GeneratedRegex(@"^<+(\w+)>")]
    private static partial Regex Written();
}

/// <summary>Controls for <see cref="SavedTextWriterGuardTests"/>; never called.</summary>
internal static class SavedTextWriterControls
{
    internal static async Task Unchecked(IMemoryItemStore store, MemoryItem item) => await store.UpsertAsync(item, "t");

    internal static async Task Checked(IPinnedContextRepository pins, SavedTextCheck check, Sprk.Bff.Api.Models.Memory.PinnedContextItem pin)
    {
        if (await check.CheckAsync(pin.Title, pin.Content, default) == Sprk.Bff.Api.Services.Ai.Safety.SentTextUse.Allowed)
        {
            await pins.CreateAsync(pin, default);
        }
    }

    internal static Func<Task> UpdateInLambda(IPinnedContextRepository pins, Sprk.Bff.Api.Models.Memory.PinnedContextItem pin) =>
        async () => await pins.UpdateAsync(pin, default);

    internal static async Task ReadsOnly(IMemoryItemStore store) => await store.GetForUserAsync("u");
}
