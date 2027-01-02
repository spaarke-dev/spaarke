using System.Reflection;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Context;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The dispatch seam, the context binder and the chat agent read what is stored on the record that a conversation is about. Every caller of one of
/// them is listed here with the route handler it serves, and each of those handlers takes a body that
/// <see cref="AiAuthorizationFilter"/> evaluates the conversation's records for (its routes are proven by
/// ChatContextAuthorizationContractTests). A Compose dispatch runs in the document session, which has to be about the same record
/// (ComposeDocumentSessionRoutingTests). A new caller is a decision for the owner of access control (projects/INDEX.md,
/// unified-access-control-r2).
/// </summary>
public sealed partial class ChatRecordContextRouteGuardTests
{
    private const string Chat = "Sprk.Bff.Api.Services.Ai.Chat.";
    private static readonly string Orchestrator = typeof(SessionDispatchOrchestrator).FullName!;
    private static readonly string Message = typeof(ChatEndpoints).FullName + ".SendMessageAsync";
    private static readonly string Dispatch = typeof(DispatchSessionEndpoint).FullName + ".DispatchAsync";
    private static readonly string Summarize = typeof(SummarizeSessionEndpoint).FullName + ".SummarizeAsync";
    private static readonly string Gate = typeof(ChatEndpoints).FullName + ".ResolveGateAsync";

    /// <summary>Who calls the dispatch seam, and the route handlers it runs under.</summary>
    private static readonly Dictionary<string, string[]> DispatchCallers = new()
    {
        [Chat + "BindingCapabilityTool.InvokeCoreAsync"] = [Message],
        [Dispatch] = [Dispatch],
        [Summarize] = [Summarize],
        [Gate] = [Gate],
    };

    /// <summary>Who calls the context binder; the orchestrator runs under the routes above.</summary>
    private static readonly Dictionary<string, string[]> BinderCallers = new()
    {
        [Chat + "PlaybookChatContextProvider.ApplyBoundContextAsync"] = [Message, Dispatch, Summarize, Gate],
        [Orchestrator + ".DispatchCoreAsync"] = [Message, Dispatch, Summarize, Gate],
        [Orchestrator + ".ResolveFileOperandAsync"] = [Message, Dispatch, Summarize, Gate],
    };

    /// <summary>Who builds a chat agent, which reads through the binder.</summary>
    private static readonly Dictionary<string, string[]> AgentCallers = new()
    {
        [Message] = [Message],
        [Chat + "AdvisoryCapabilityRunner.RunAsync"] = [Message, Dispatch, Summarize, Gate],
    };

    [Fact(DisplayName = "Every caller of the dispatch seam and of the context binder is listed, and no entry is stale")]
    public void EveryCallerIsListed()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

        Assert.Equal(DispatchCallers.Keys.Order(StringComparer.Ordinal), MethodsThat(module.Types, IsDispatch));
        Assert.Equal(BinderCallers.Keys.Order(StringComparer.Ordinal), MethodsThat(module.Types, IsBind));
        Assert.Equal(AgentCallers.Keys.Order(StringComparer.Ordinal), MethodsThat(module.Types, IsAgent));
    }

    [Fact(DisplayName = "Every route handler behind them takes a body that the chat-context evaluation is keyed on")]
    public void EveryRouteIsEvaluated()
    {
        var evaluated = (Type[])typeof(AiAuthorizationFilter)
            .GetField("ChatContextRequestTypes", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

        Assert.All(DispatchCallers.Values.Concat(BinderCallers.Values).Concat(AgentCallers.Values).SelectMany(h => h).Distinct(), handler =>
        {
            var dot = handler.LastIndexOf('.');
            var method = typeof(Program).Assembly.GetType(handler[..dot])!
                .GetMethod(handler[(dot + 1)..], BindingFlags.NonPublic | BindingFlags.Static)!;
            Assert.Contains(method.GetParameters(), p => evaluated.Contains(p.ParameterType));
        });
    }

    [Theory(DisplayName = "The scan finds a call in an async method and in a lambda, and nothing else")]
    [InlineData("Dispatches", true, false, false)]
    [InlineData("BindsInLambda", false, true, false)]
    [InlineData("BuildsAnAgent", false, false, true)]
    [InlineData("Neither", false, false, false)]
    public void Controls(string method, bool dispatches, bool binds, bool builds)
    {
        using var module = ModuleDefinition.ReadModule(typeof(ChatRecordContextRouteControls).Assembly.Location);
        TypeDefinition[] type = [module.GetType(typeof(ChatRecordContextRouteControls).FullName)];
        var name = type[0].FullName + "." + method;

        Assert.Equal(dispatches, MethodsThat(type, IsDispatch).Contains(name));
        Assert.Equal(binds, MethodsThat(type, IsBind).Contains(name));
        Assert.Equal(builds, MethodsThat(type, IsAgent).Contains(name));
    }

    private static bool IsDispatch(MethodReference m) => m.DeclaringType.FullName == Orchestrator && m.Name == "DispatchAsync";

    private static bool IsAgent(MethodReference m) =>
        m.DeclaringType.FullName == typeof(SprkChatAgentFactory).FullName && m.Name == nameof(SprkChatAgentFactory.CreateAgentAsync);

    /// <summary>The interface method and the one of the class behind it.</summary>
    private static bool IsBind(MethodReference m) =>
        m.Name == "BindAsync" && (m.DeclaringType.FullName == typeof(IContextBinder).FullName || m.DeclaringType.FullName == typeof(ContextBinder).FullName);

    private static List<string> MethodsThat(IEnumerable<TypeDefinition> types, Func<MethodReference, bool> calls) =>
        types.SelectMany(AllMethods)
            .Where(m => m.HasBody && m.Body.Instructions.Any(i => i.Operand is MethodReference called && calls(called)))
            .Select(NameOf).Distinct().Order(StringComparer.Ordinal).ToList();

    private static IEnumerable<MethodDefinition> AllMethods(TypeDefinition type) =>
        type.Methods.Concat(type.NestedTypes.SelectMany(AllMethods));

    /// <summary>The method as written: the body of an async method or a lambda carries the name of the method it is in.</summary>
    private static string NameOf(MethodReference method)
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

/// <summary>Controls for <see cref="ChatRecordContextRouteGuardTests"/>; never called.</summary>
internal static class ChatRecordContextRouteControls
{
    internal static async Task Dispatches(SessionDispatchOrchestrator orchestrator, SessionDispatchRequest request)
    {
        await foreach (var _ in orchestrator.DispatchAsync(request))
        {
        }
    }

    internal static Func<Task> BindsInLambda(IContextBinder binder, ContextBindingRequest request) =>
        async () => await binder.BindAsync(request, default);

    internal static Task BuildsAnAgent(SprkChatAgentFactory factory) =>
        factory.CreateAgentAsync(string.Empty, string.Empty, null, string.Empty);

    internal static string Neither(SessionDispatchOrchestrator orchestrator) => orchestrator.ToString()!;
}
