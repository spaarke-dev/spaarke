using Sprk.Bff.Api.Api.Mcp.LegalOperations.Rules;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 604 (uac-r2 pass 1 K1, K2): the read-only rules MCP tools take the rules routes' OWN decisions, and they cannot drift
/// apart. Read from the compiled IL (async state machines attributed to the method that declares them), so a comment or a dead string cannot satisfy it.
/// <list type="bullet">
/// <item>K1: the internal-caller route filter and the tools' decision reach ONE classification, <c>RulesEndpoints.ClassifyInternalCallerAsync</c>, and
/// nothing else in <c>RulesEndpoints</c> asks <see cref="CallerExternality.ClassifyCallerAsync"/>: a change to "who is internal" reaches both.</item>
/// <item>K2: <c>ExplainDeadlineTool.RunAsync</c> asks <see cref="RulesToolSupport.AuthorizeAsync"/> with <c>"read"</c> BEFORE
/// <see cref="ProvenanceService.GetAsync"/> (an app-only read), as <c>GET /api/rules/tasks/{id}/provenance</c> does.</item>
/// </list>
/// </summary>
public sealed class RulesMcpToolDecisionGuardTests
{
    private static List<(string Source, System.Reflection.MethodBase Target)> CallsOf(Type type) =>
        IlCallScan.MethodReferences(IlCallScan.WithNested(type))
            .Select(r => (IlCallScan.SourceMethodName(r.Caller, r.CallerMethod), r.Target))
            .ToList();

    [Fact(DisplayName = "604 K1: the internal-caller filter and the MCP tools' decision call ONE classification; nothing else in RulesEndpoints asks the externality")]
    public void TheFilterAndTheTools_ReachOneClassification()
    {
        var calls = CallsOf(typeof(RulesEndpoints));
        bool Calls(string source, Type target, string method) =>
            calls.Any(c => c.Source == source && c.Target.DeclaringType == target && c.Target.Name == method);

        Assert.True(Calls(nameof(RulesEndpoints.RequireInternalCallerAsync), typeof(RulesEndpoints), nameof(RulesEndpoints.ClassifyInternalCallerAsync)),
            "The route filter must classify through RulesEndpoints.ClassifyInternalCallerAsync.");
        Assert.True(Calls(nameof(RulesEndpoints.DecideInternalCallerAsync), typeof(RulesEndpoints), nameof(RulesEndpoints.ClassifyInternalCallerAsync)),
            "The tools' decision must classify through RulesEndpoints.ClassifyInternalCallerAsync.");

        var askers = calls
            .Where(c => c.Target.DeclaringType == typeof(CallerExternality) && c.Target.Name == nameof(CallerExternality.ClassifyCallerAsync))
            .Select(c => c.Source)
            .Distinct()
            .ToList();
        Assert.Equal([nameof(RulesEndpoints.ClassifyInternalCallerAsync)], askers);

        // And the tools ask that decision (the other half of the path is pinned by InteractiveRulesCallerGuardTests).
        Assert.Contains(CallsOf(typeof(RulesToolSupport)), c => c.Source == nameof(RulesToolSupport.AuthorizeAsync)
                                                              && c.Target.DeclaringType == typeof(RulesEndpoints)
                                                              && c.Target.Name == nameof(RulesEndpoints.DecideInternalCallerAsync));
    }

    [Fact(DisplayName = "604 K2: spaarke_explain_deadline asks AuthorizeAsync with \"read\" before the app-only provenance read")]
    public void ExplainDeadline_AuthorizesRead_BeforeTheProvenanceRead()
    {
        var run = CallsOf(typeof(ExplainDeadlineTool)).Where(c => c.Source == nameof(ExplainDeadlineTool.RunAsync)).Select(c => c.Target).ToList();

        var authorize = run.FindIndex(t => t.DeclaringType == typeof(RulesToolSupport) && t.Name == nameof(RulesToolSupport.AuthorizeAsync));
        var read = run.FindIndex(t => t.DeclaringType == typeof(ProvenanceService) && t.Name == nameof(ProvenanceService.GetAsync));
        Assert.True(authorize >= 0, "ExplainDeadlineTool.RunAsync must call RulesToolSupport.AuthorizeAsync.");
        Assert.True(read >= 0, "ExplainDeadlineTool.RunAsync reads the provenance through ProvenanceService.GetAsync (the guard is armed).");
        Assert.True(authorize < read, "The decision comes before the read.");

        Assert.Contains(
            IlCallScan.StringLoads(IlCallScan.WithNested(typeof(ExplainDeadlineTool))),
            s => IlCallScan.SourceMethodName(s.Caller, s.CallerMethod) == nameof(ExplainDeadlineTool.RunAsync) && s.Value == "read");
    }
}
