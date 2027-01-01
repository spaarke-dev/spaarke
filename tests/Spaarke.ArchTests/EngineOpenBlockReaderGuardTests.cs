using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 411c R3 S3/S4 (uac-r2 condition 3, 2026-12-15): <see cref="EngineOpenBlockReader"/> reads every engine row of a
/// right APP-ONLY, so its answer is for the engine's own DECISIONS only; anything shown to a person is read as that person. Read from the
/// COMPILED IL (<see cref="IlCallScan"/>) and from member signatures:
/// <list type="number">
/// <item>Only the two engine decision sites (<see cref="EvaluateActionJobHandler"/>, <see cref="ActionPlanEvaluator"/>) call, build or name (a type
/// token, a cast, a <c>typeof</c>) the reader or its result; no endpoint, MCP tool or other service does.</item>
/// <item>No type outside the reader and the decision sites declares a field, property, parameter or return of the reader or its result, and no
/// endpoint type or response shape (a <c>*Response</c>, <c>*View</c> or <c>*Dto</c>, or any type of the <c>Sprk.Bff.Api.Api</c> namespaces)
/// carries an <see cref="OpenBlock"/>: a response cannot carry what the reader read.</item>
/// <item>No type of the interactive namespace (<c>*.Rules.Interactive</c>: <see cref="InteractiveRulesService"/>, the person's preview and draft)
/// uses the reader: the person's draft uses only blocks from the caller's own read (task 408b-2, 2026-12-30, in place of uac-r2 ruling 1 (c), no open blocks; the preview of a recorded Action
/// still evaluates with none). Any change comes back to uac-r2.</item>
/// <item>One hop out: <see cref="ActionPlanEvaluator.EvaluateAsync"/> (which reads) is called only by <see cref="RecalculationJobHandler"/>, a queue
/// consumer, so no endpoint reaches the reader through the recalculation evaluator either.</item>
/// </list>
/// Each pin has must-fire and must-not-fire controls. Not visible to a scan: the reader resolved by a name assembled at run time.
/// Enforced by: this scan (CI and the Stop hook).
/// </summary>
public sealed class EngineOpenBlockReaderGuardTests
{
    /// <summary>The reader and the result it answers; and (task 408b-2) those of the Tasks people left out, read as app-only for the same two sites.</summary>
    private static readonly Type[] ReaderTypes =
        [typeof(EngineOpenBlockReader), typeof(EngineOpenBlocksResult), typeof(EngineLeftOutTaskReader), typeof(EngineLeftOutTasksResult)];

    /// <summary>What no response shape carries.</summary>
    private static readonly Type[] BlockTypes = [typeof(OpenBlock), typeof(OpenBlockMember), typeof(LeftOutBlock), typeof(LeftOutMember)];

    /// <summary>The engine decision sites (task 403's <c>OpenBlocks = []</c> sites that are not on a person's path).</summary>
    private static readonly Type[] DecisionSites = [typeof(EvaluateActionJobHandler), typeof(ActionPlanEvaluator)];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    private static bool IsReaderType(Type? type) => type is not null && ReaderTypes.Contains(type);

    // ── 1. Who uses it ──

    /// <summary>The outermost types (not the reader nor a decision site) that call, build or name the reader or its result in IL.</summary>
    private static (Type Type, string Form)[] UsesOutside(IEnumerable<Type> types)
    {
        var all = types.ToArray();
        var calls = IlCallScan.MethodReferences(all)
            .Where(r => IsReaderType(r.Target.DeclaringType))
            .Select(r => (Type: IlCallScan.Outermost(r.Caller), Form: $"{r.Target.DeclaringType!.Name}.{r.Target.Name}"));
        var tokens = IlCallScan.TypeReferences(all)
            .Where(r => IsReaderType(r.Target))
            .Select(r => (Type: IlCallScan.Outermost(r.Caller), Form: $"type {r.Target.Name}"));

        return calls.Concat(tokens)
            .Where(u => !ReaderTypes.Contains(u.Type) && !DecisionSites.Contains(u.Type))
            .Distinct()
            .OrderBy(u => u.Type.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    [Fact(DisplayName = "411c condition 3: only the engine decision sites use the app-only open-block reader (no endpoint, MCP tool or other service)")]
    public void OnlyTheDecisionSites_UseTheReader()
    {
        var outside = UsesOutside(BffTypes.Value);
        Assert.True(outside.Length == 0,
            "EngineOpenBlockReader reads app-only: its answer is for the engine's own decisions, never shown to a person. Used by:\n" +
            string.Join("\n", outside.Select(o => $"{o.Type.FullName} ({o.Form})")));

        // Armed, and not stale: every decision site calls ReadAsync.
        foreach (var site in DecisionSites)
        {
            Assert.Contains(IlCallScan.MethodReferences(IlCallScan.WithNested(site)), r => r.Target.DeclaringType == typeof(EngineOpenBlockReader) && r.Target.Name == nameof(EngineOpenBlockReader.ReadAsync));
            Assert.Contains(IlCallScan.MethodReferences(IlCallScan.WithNested(site)), r => r.Target.DeclaringType == typeof(EngineLeftOutTaskReader) && r.Target.Name == nameof(EngineLeftOutTaskReader.ReadAsync));
        }
    }

    // ── 2. What carries it ──

    /// <summary>Whether <paramref name="type"/> is, or is built from (generic arguments, arrays), one of <paramref name="targets"/>.</summary>
    private static bool Mentions(Type type, Type[] targets)
    {
        if (targets.Contains(type))
            return true;
        if (type.HasElementType && type.GetElementType() is { } element)
            return Mentions(element, targets);
        return type.IsGenericType && type.GetGenericArguments().Any(a => Mentions(a, targets));
    }

    /// <summary>The member signature types (fields, properties, parameters, returns) a type declares itself.</summary>
    private static IEnumerable<(string Member, Type Type)> SignatureTypes(Type type)
    {
        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var field in type.GetFields(Declared))
            yield return (field.Name, field.FieldType);
        foreach (var property in type.GetProperties(Declared))
            yield return (property.Name, property.PropertyType);
        foreach (var method in type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)))
        {
            if (method is MethodInfo info)
                yield return (method.Name, info.ReturnType);
            foreach (var parameter in method.GetParameters())
                yield return ($"{method.Name}({parameter.Name})", parameter.ParameterType);
        }
    }

    private static bool IsResponseShape(Type type) =>
        (type.Namespace ?? "").StartsWith("Sprk.Bff.Api.Api", StringComparison.Ordinal)
        || type.Name.EndsWith("Response", StringComparison.Ordinal) || type.Name.EndsWith("View", StringComparison.Ordinal)
        || type.Name.EndsWith("Dto", StringComparison.Ordinal);

    /// <summary>The members, outside the reader and the decision sites, whose signature carries the reader or its result, or (on a response shape) an open block.</summary>
    private static (Type Type, string Member)[] CarriersOutside(IEnumerable<Type> types) =>
        types
            .Where(t => !ReaderTypes.Contains(IlCallScan.Outermost(t)) && !DecisionSites.Contains(IlCallScan.Outermost(t)))
            .SelectMany(t => SignatureTypes(t)
                .Where(s => Mentions(s.Type, ReaderTypes) || (IsResponseShape(t) && Mentions(s.Type, BlockTypes)))
                .Select(s => (Type: t, s.Member)))
            .Distinct()
            .OrderBy(c => c.Type.FullName, StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "411c condition 3: no response shape or endpoint type carries the reader's answer or an open block")]
    public void NoResponseShape_CarriesTheReadersAnswer()
    {
        var carriers = CarriersOutside(BffTypes.Value);
        Assert.True(carriers.Length == 0,
            "The reader's answer reaches only the evaluation: no DTO, view, response or endpoint type may carry it. Carried by:\n" +
            string.Join("\n", carriers.Select(c => $"{c.Type.FullName}.{c.Member}")));
    }

    // ── 3. Never in the interactive service ──

    private const string InteractiveNamespaceSuffix = ".Rules.Interactive";

    /// <summary>The outermost types of a <c>*.Rules.Interactive</c> namespace that call, build or name the reader or its result.</summary>
    private static Type[] InteractiveUsers(IEnumerable<Type> types) =>
        UsesOutside(types)
            .Select(u => u.Type)
            .Where(t => (t.Namespace ?? "").EndsWith(InteractiveNamespaceSuffix, StringComparison.Ordinal))
            .Distinct()
            .ToArray();

    [Fact(DisplayName = "411c/408b-2: the person's draft uses only blocks from the caller's own read; no type of the interactive service uses the app-only open-block reader")]
    public void TheInteractiveService_NeverUsesTheReader()
    {
        var users = InteractiveUsers(BffTypes.Value);
        Assert.True(users.Length == 0,
            "The person's draft uses only blocks from the caller's own read; a change here goes back to uac-r2. Used by:\n" +
            string.Join("\n", users.Select(t => t.FullName)));

        // The one read of them is the caller's: the timeline's reader, built over the caller's own Dataverse client.
        Assert.Contains(IlCallScan.MethodReferences(IlCallScan.WithNested(typeof(InteractiveRulesService))),
            r => r.Target.DeclaringType == typeof(ActualEventReader) && r.Target.Name == nameof(ActualEventReader.ReadAsync));
        Assert.Contains(typeof(ActualEventReader).GetConstructors().Single().GetParameters(), p => p.ParameterType == typeof(IDataverseUserClient));

        // Armed: the real service is in the namespace the pin reads.
        Assert.EndsWith(InteractiveNamespaceSuffix, typeof(InteractiveRulesService).Namespace, StringComparison.Ordinal);
        Assert.Equal(new[] { typeof(Controls.Rules.Interactive.OpenBlockReaderControlInteractive) },
            InteractiveUsers(IlCallScan.WithNested(typeof(Controls.Rules.Interactive.OpenBlockReaderControlInteractive))));
        Assert.Empty(InteractiveUsers(IlCallScan.WithNested(typeof(OpenBlockReaderControlCaller))));
    }

    /// <summary>The outermost types, other than the evaluator and its one caller, that call <see cref="ActionPlanEvaluator.EvaluateAsync"/>.</summary>
    private static Type[] EvaluatorCallersOutside(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .Where(r => r.Target.DeclaringType == typeof(ActionPlanEvaluator) && r.Target.Name == nameof(ActionPlanEvaluator.EvaluateAsync))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => t != typeof(ActionPlanEvaluator) && t != typeof(RecalculationJobHandler))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "411c condition 3: the recalculation evaluator, which reads the open blocks, is called only by the recalculation job")]
    public void TheRecalculationEvaluator_IsCalledOnlyByItsJob()
    {
        var outside = EvaluatorCallersOutside(BffTypes.Value);
        Assert.True(outside.Length == 0,
            "ActionPlanEvaluator.EvaluateAsync reads the app-only open blocks: only RecalculationJobHandler may call it. Called by:\n" +
            string.Join("\n", outside.Select(t => t.FullName)));
        Assert.Contains(IlCallScan.MethodReferences(IlCallScan.WithNested(typeof(RecalculationJobHandler))),
            r => r.Target.DeclaringType == typeof(ActionPlanEvaluator) && r.Target.Name == nameof(ActionPlanEvaluator.EvaluateAsync));
        Assert.Equal(new[] { typeof(OpenBlockReaderControlEvaluatorCaller) }, EvaluatorCallersOutside(IlCallScan.WithNested(typeof(OpenBlockReaderControlEvaluatorCaller))));
        Assert.Empty(EvaluatorCallersOutside(IlCallScan.WithNested(typeof(OpenBlockReaderControlNameOnly))));
    }

    [Fact(DisplayName = "411c condition 3 controls: a call, a type token and a response shape fire; a name or a code constant does not")]
    public void ThePins_MustFireAndMustNotFire()
    {
        Assert.Contains(UsesOutside(IlCallScan.WithNested(typeof(OpenBlockReaderControlCaller))), u => u.Type == typeof(OpenBlockReaderControlCaller));
        Assert.Contains(UsesOutside(IlCallScan.WithNested(typeof(OpenBlockReaderControlTypeToken))), u => u.Type == typeof(OpenBlockReaderControlTypeToken));
        Assert.Contains(CarriersOutside([typeof(OpenBlockReaderControlResponse)]), c => c.Member == nameof(OpenBlockReaderControlResponse.Blocks));
        Assert.Contains(CarriersOutside([typeof(OpenBlockControlView)]), c => c.Member == nameof(OpenBlockControlView.Blocks));
        Assert.Contains(UsesOutside(IlCallScan.WithNested(typeof(LeftOutReaderControlCaller))), u => u.Type == typeof(LeftOutReaderControlCaller));
        Assert.Contains(CarriersOutside([typeof(LeftOutControlView)]), c => c.Member == nameof(LeftOutControlView.Blocks));

        // Must not fire: the reader named (nameof) and its codes used (constants are folded in), an open block on a non-response service type.
        Assert.Empty(UsesOutside(IlCallScan.WithNested(typeof(OpenBlockReaderControlNameOnly))));
        Assert.Empty(CarriersOutside([typeof(OpenBlockReaderControlNameOnly), typeof(OpenBlockControlEngineService)]));
        Assert.DoesNotContain(typeof(OpenBlockReaderControlCaller), DecisionSites);
    }
}

/// <summary>MUST FIRE (1): a call to the reader.</summary>
internal static class OpenBlockReaderControlCaller
{
    internal static Task<EngineOpenBlocksResult> Run(EngineOpenBlockReader reader) => reader.ReadAsync([Guid.NewGuid()], Guid.NewGuid(), null, CancellationToken.None);
}

/// <summary>MUST FIRE (4): a caller of the recalculation evaluator that is not its job.</summary>
internal static class OpenBlockReaderControlEvaluatorCaller
{
    internal static Task<ActionPlanEvaluation> Run(ActionPlanEvaluator evaluator) => evaluator.EvaluateAsync(Guid.NewGuid(), null!, null!, null!, CancellationToken.None);
}

/// <summary>MUST FIRE (1): the reader resolved by its type token, with no direct call.</summary>
internal static class OpenBlockReaderControlTypeToken
{
    internal static object? Run(IServiceProvider services) => services.GetService(typeof(EngineOpenBlockReader));
}

/// <summary>MUST FIRE (2): a response carrying the reader's answer.</summary>
internal sealed record OpenBlockReaderControlResponse(EngineOpenBlocksResult Blocks);

/// <summary>MUST FIRE (2): a view carrying open blocks.</summary>
internal sealed record OpenBlockControlView(IReadOnlyList<OpenBlock> Blocks);

/// <summary>MUST FIRE (1): a call to the reader of the left-out Tasks.</summary>
internal static class LeftOutReaderControlCaller
{
    internal static Task<EngineLeftOutTasksResult> Run(EngineLeftOutTaskReader reader) => reader.ReadAsync([Guid.NewGuid()], Guid.NewGuid(), null, [], CancellationToken.None);
}

/// <summary>MUST FIRE (2): a view carrying left-out Tasks.</summary>
internal sealed record LeftOutControlView(IReadOnlyList<LeftOutBlock> Blocks);

/// <summary>MUST NOT FIRE: the reader's name and its code constants.</summary>
internal static class OpenBlockReaderControlNameOnly
{
    internal static string Run() => nameof(EngineOpenBlockReader) + EngineOpenBlockCodes.Unavailable;
}

/// <summary>MUST NOT FIRE (2): open blocks on a service type that is not a response shape (the evaluation context's own carrier).</summary>
internal sealed class OpenBlockControlEngineService
{
    internal IReadOnlyList<OpenBlock> Blocks { get; init; } = [];
}
