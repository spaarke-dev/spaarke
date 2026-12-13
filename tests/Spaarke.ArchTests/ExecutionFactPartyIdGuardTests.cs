using Sprk.Bff.Api.Services.Rules.Facts;
using Xunit;
using EngineFacts = Spaarke.Rules.Evaluation.FactSnapshot;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1, uac-r2 pre-master ruling (2026-12-13): nothing under <c>Services/Rules/Execution</c> takes a party id from the fact
/// snapshot (the IP fact document's parties: <c>currentOwnership[].partyId</c>, <c>annuityProviderId</c>, ...) into an assignee or an assignee-slot
/// write (<c>TaskAssigneeRoles</c>, <c>EngineEventCreator</c>'s assignee binds, <c>AssignedToDefaults</c>). Assignees come only from the record the
/// Task is about (the closed role map of task 421) and the source Action, never from facts a fact source supplies.
/// </summary>
/// <remarks>
/// <para><b>What is pinned (IL), and why it is wider than the sentence above.</b> IL cannot follow a value from a fact read into a column write, so
/// the guard pins the sound over-approximation that holds today with no exception: no type of the Execution namespaces references a fact-snapshot
/// type at all (a method or a type token of <c>Spaarke.Rules.Evaluation.FactSnapshot</c>, <c>FactValue</c>, <c>LinkFact</c>,
/// <c>IpFactDocument</c>, or any type of <c>Sprk.Bff.Api.Services.Rules.Facts</c>), and no string constant there names a party fact
/// (<c>partyId</c>, <c>annuityProvider</c>, <c>currentOwnership</c>, <c>parties</c>, case-insensitive). The executor applies a plan; the plan is the
/// evaluator's, and the facts stay on the evaluation side. A change that needs facts in Execution changes this guard in the same change, and says
/// how no party id reaches an assignee.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>ExecutionPartyIdControl*</c> fixtures.
/// Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class ExecutionFactPartyIdGuardTests
{
    private const string ExecutionNamespace = "Sprk.Bff.Api.Services.Rules.Execution";
    private const string FactsNamespace = "Sprk.Bff.Api.Services.Rules.Facts";

    /// <summary>The engine's fact types (Spaarke.Rules): the snapshot, its values and links, and the IP fact document reader.</summary>
    private static readonly Type[] EngineFactTypes =
    [
        typeof(EngineFacts), typeof(Spaarke.Rules.Evaluation.FactValue), typeof(Spaarke.Rules.Evaluation.LinkFact), typeof(Spaarke.Rules.Evaluation.IpFactDocument),
    ];

    /// <summary>Party-fact names, matched case-insensitively inside any string constant.</summary>
    private static readonly string[] PartyTokens = ["partyid", "annuityprovider", "currentownership", "parties"];

    private static readonly Lazy<IReadOnlyList<Type>> ExecutionTypes = new(() =>
        typeof(Program).Assembly.GetTypes()
            .Where(t => IlCallScan.Outermost(t).Namespace is { } ns && (ns == ExecutionNamespace || ns.StartsWith(ExecutionNamespace + ".", StringComparison.Ordinal)))
            .ToArray());

    [Fact(DisplayName = "uac-r2 pre-master: nothing under Services/Rules/Execution reads the fact snapshot or names a party fact, so no party id reaches an assignee write")]
    public void Execution_ReadsNoFactSnapshot_AndNamesNoPartyFact()
    {
        Assert.True(ExecutionTypes.Value.Count > 20, "the scan is armed: the Execution namespaces' types are found");
        Assert.Contains(ExecutionTypes.Value, t => t.Name == "TaskAssigneeRoles");
        Assert.Contains(ExecutionTypes.Value, t => t.Name == "EngineEventCreator");

        var findings = Findings(ExecutionTypes.Value);

        Assert.True(findings.Length == 0,
            "Services/Rules/Execution must not take party ids from the fact snapshot into an assignee or assignee-slot write (uac-r2 pre-master ruling, "
            + "2026-12-13). Findings:\n" + string.Join("\n", findings));
    }

    [Fact(DisplayName = "uac-r2 pre-master guard controls: reading the snapshot, resolving facts, typeof a fact type or naming a party fact fires; a plan's role list and nameof do not")]
    public void Detector_MustFireAndMustNotFire()
    {
        foreach (var type in new[]
                 {
                     typeof(ExecutionPartyIdControlReadsTheSnapshot), typeof(ExecutionPartyIdControlResolvesFacts),
                     typeof(ExecutionPartyIdControlTypeofTheSnapshot), typeof(ExecutionPartyIdControlNamesAPartyFact),
                 })
        {
            Assert.True(Findings(IlCallScan.WithNested(type)).Length > 0, type.Name + " must fire");
        }

        Assert.Empty(Findings(IlCallScan.WithNested(typeof(ExecutionPartyIdControlRolesOnly))));
    }

    private static bool IsFactType(Type? type) =>
        type is not null
        && (EngineFactTypes.Contains(type)
            || IlCallScan.Outermost(type).Namespace == FactsNamespace
            || (type.IsGenericType && type.GetGenericArguments().Any(IsFactType))
            || (type.HasElementType && IsFactType(type.GetElementType())));

    private static string[] Findings(IEnumerable<Type> types)
    {
        var list = types.ToList();
        string Where(Type caller, System.Reflection.MethodBase method) =>
            $"{IlCallScan.Outermost(caller).FullName}.{IlCallScan.SourceMethodName(caller, method)}";

        var methods = IlCallScan.MethodReferences(list)
            .Where(r => IsFactType(r.Target.DeclaringType)
                        || (r.Target is System.Reflection.MethodInfo { IsGenericMethod: true } g && g.GetGenericArguments().Any(IsFactType)))
            .Select(r => $"{Where(r.Caller, r.CallerMethod)} calls {IlCallScan.Describe(r.Target)}");
        var typeRefs = IlCallScan.TypeReferences(list)
            .Where(r => IsFactType(r.Target))
            .Select(r => $"{Where(r.Caller, r.CallerMethod)} references {r.Target.FullName}");
        var strings = IlCallScan.StringLoads(list)
            .Where(r => PartyTokens.Any(token => r.Value.Contains(token, StringComparison.OrdinalIgnoreCase)))
            .Select(r => $"{Where(r.Caller, r.CallerMethod)} names a party fact: \"{r.Value}\"");

        return methods.Concat(typeRefs).Concat(strings).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }
}

// Compiled control fixtures for ExecutionFactPartyIdGuardTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: an assignee taken from the engine fact snapshot.</summary>
internal static class ExecutionPartyIdControlReadsTheSnapshot
{
    internal static Dictionary<string, object?> Run(EngineFacts facts) =>
        new() { ["sprk_assignedto"] = facts.TryGet("asset.annuityProviderId", out var value) ? value : null };
}

/// <summary>MUST FIRE: the facts resolved inside Execution (in a lambda).</summary>
internal static class ExecutionPartyIdControlResolvesFacts
{
    internal static Func<Task<FactResolution>> Run(IFactResolver facts, FactRequest request) => () => facts.ResolveAsync(request);
}

/// <summary>MUST FIRE: a fact type named by <c>typeof</c>.</summary>
internal static class ExecutionPartyIdControlTypeofTheSnapshot
{
    internal static Type Run() => typeof(Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot);
}

/// <summary>MUST FIRE: a party fact named by its path.</summary>
internal static class ExecutionPartyIdControlNamesAPartyFact
{
    internal static string Run() => "currentOwnership[0].partyId";
}

/// <summary>MUST NOT FIRE: the plan's role codes, and only the NAME of a fact type.</summary>
internal static class ExecutionPartyIdControlRolesOnly
{
    internal static string Run(IReadOnlyList<string> roles) => string.Join(",", roles) + nameof(EngineFacts) + nameof(FactSnapshot);
}
