using System.Reflection;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Services.Ai;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// FR-07, issue #3663 (guard part), ADR-039: the node engine is frozen. Its two execution entry points,
/// <see cref="IPlaybookOrchestrationService.ExecuteAsync"/> and <see cref="IPlaybookOrchestrationService.ExecuteAppOnlyAsync"/>,
/// have a fixed list of callers (spaarke-ai-platform-consolidation-r1 design §4). Every new capability goes through the
/// cataloged Action path, so a NEW caller of the engine grows the set of callers tasks 064, 065, 066 and the node-engine
/// retirement (r2) have to move, and it lands new capability on the engine ADR-039 says nothing new may land on.
///
/// <para><b>Ratchet.</b> Every type in <c>Sprk.Bff.Api</c> that calls either entry point must be an engine type
/// (<see cref="IsEngineType"/>) or a named entry in <see cref="Baseline"/>. A NEW caller fails the build (do not add it to
/// the baseline; use an Action through <c>IActionRunner</c> or a coded workflow). A baseline type that no longer calls the
/// engine also fails (the baseline is stale: delete the entry in the change that moves the caller), so the list only
/// shrinks. Status, history, validate and cancel calls are not the rule (ADR-039 freezes execution), so they never count.</para>
///
/// <para><b>Scope and method.</b> A compiled scan, not a text scan: <see cref="IlCallScan"/> reads every call, virtual call,
/// delegate creation and method token in the BFF assembly, so a call behind a lambda, an async state machine, a local
/// function or a service-locator <c>GetRequiredService</c> receiver is still seen. A call counts when its target method is
/// named <c>ExecuteAsync</c> or <c>ExecuteAppOnlyAsync</c> and is declared on <see cref="IPlaybookOrchestrationService"/> or
/// a type that implements it. Compiler-generated types are attributed to their outermost type.</para>
///
/// <para><b>Known limit (K1).</b> A call chosen at run time by reflection or by a late binder is not a method reference
/// and is not seen; only deliberately adversarial code reaches it.</para>
///
/// <para><b>Enforced by:</b> this guard (ArchTest ratchet, blocking tier). Tasks 065 and 066 delete their entries; 064 and r2
/// delete the rest.</para>
/// </summary>
public sealed class NodeEngineCallerRatchetTests
{
    private static readonly string[] EntryPointNames = ["ExecuteAsync", "ExecuteAppOnlyAsync"];

    /// <summary>The engine's own types: the implementation and its null object.</summary>
    private static readonly string[] EngineTypes =
    [
        "Sprk.Bff.Api.Services.Ai.PlaybookOrchestrationService",
        "Sprk.Bff.Api.Services.Ai.NullPlaybookOrchestrationService",
    ];

    /// <summary>The engine's node executors live in this namespace; they are the engine, not callers of it.</summary>
    private const string NodesNamespace = "Sprk.Bff.Api.Services.Ai.Nodes.";

    /// <summary>
    /// The callers design §4 lists (census 2026-12-08), each with the task that removes it. May shrink, never grow: a new
    /// caller is a new failure, not a new entry. Remove an entry in the change that moves its caller; the guard fails on a
    /// stale entry.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Baseline = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Sprk.Bff.Api.Api.Ai.PlaybookRunEndpoints"] =
            "REST playbook run (PlaybookRunEndpoints, person run); moves with the node-engine retirement (r2, #3663)",
        ["Sprk.Bff.Api.Api.Ai.AnalysisEndpoints"] =
            "analysis stream endpoint runs a playbook through the engine; moves with the node-engine retirement (r2, #3663)",
        ["Sprk.Bff.Api.Services.Ai.AnalysisOrchestrationService"] =
            "legacy orchestrator and the engine call each other (design §4); moves with the node-engine retirement (r2, #3663)",
        ["Sprk.Bff.Api.Services.Ai.PublicContracts.WorkspacePrefillAi"] =
            "ExecutePlaybookAsync for the AI summary (WorkspaceAiService); moves with the node-engine retirement (r2, #3663)",
        ["Sprk.Bff.Api.Services.Ai.Insights.InsightsOrchestrator"] =
            "the Insights pipelines OQ-2 left on the engine (person and system runs); moves with the node-engine retirement (r2, #3663)",
        ["Sprk.Bff.Api.Services.Ai.PlaybookSchedulerJob"] =
            "scheduled playbook runs (system); task 064 moves scheduled runs onto the BFF runner",
        ["Sprk.Bff.Api.Services.Ai.PlaybookRuns.DetachedPlaybookRunner"] =
            "Copilot spaarke_run_playbook person run (detached runner); moves with the node-engine retirement (r2, #3663)",
        ["Sprk.Bff.Api.Services.Ai.AppOnlyAnalysisService"] =
            "non-default playbook-name fallback branch (design §4, mostly dead); task 066 removes the profile engine fallback",
    };

    // =============================================================================================

    [Fact(DisplayName = "FR-07: only the engine's own types plus the named baseline call the node engine's ExecuteAsync / ExecuteAppOnlyAsync")]
    public void NoNewNodeEngineCallers()
    {
        var callers = EngineCallers(typeof(Program).Assembly.GetTypes());
        var problems = FindDrift(callers.Keys.ToList(), IsEngineType, Baseline);

        Assert.True(
            problems.Count == 0,
            "The node engine is frozen (ADR-039): IPlaybookOrchestrationService.ExecuteAsync / ExecuteAppOnlyAsync have a fixed "
            + "caller list (spaarke-ai-platform-consolidation-r1 design §4).\n"
            + "NEW CALLER: do not call the engine and do not add a baseline entry; run the capability as a cataloged Action "
            + "(IActionRunner) or a coded workflow (ICodedWorkflow).\n"
            + "STALE BASELINE: the caller has moved; delete its entry from Baseline in this file.\n\n"
            + string.Join("\n", problems.Select(p => Describe(p, callers))));
    }

    [Fact(DisplayName = "FR-07: every baseline entry names a reason (at least 20 characters)")]
    public void EveryBaselineEntryHasAReason()
    {
        var unexplained = Baseline.Where(kv => kv.Value.Trim().Length < 20).Select(kv => kv.Key).ToList();

        Assert.True(unexplained.Count == 0, "Baseline entries need a written reason: " + string.Join(", ", unexplained));
    }

    [Fact(DisplayName = "FR-07: the baseline never exceeds design §4's eight callers and each reason names the task that removes it")]
    public void BaselineIsTheDesignCallerList()
    {
        // Design §4 lists eight caller types; the baseline may fall below that as tasks 064-066 and r2 land, never rise above it.
        Assert.True(Baseline.Count <= 8, $"The baseline holds {Baseline.Count} entries; design §4 has eight callers and the list only shrinks.");

        var withoutOwner = Baseline
            .Where(kv => !kv.Value.Contains("task 0", StringComparison.Ordinal) && !kv.Value.Contains("r2", StringComparison.Ordinal))
            .Select(kv => kv.Key)
            .ToList();
        Assert.True(withoutOwner.Count == 0, "Baseline reasons must name the task or project that removes the entry: " + string.Join(", ", withoutOwner));
    }

    // =============================================================================================
    // Must-fire controls: the detector reports a caller by name
    // =============================================================================================

    [Fact(DisplayName = "FR-07 must-fire: a type calling ExecuteAsync outside the baseline is reported by name")]
    public void MustFire_ExecuteAsyncCaller_IsReportedByName()
    {
        var callers = EngineCallers([typeof(FixtureCallsExecuteAsync)]);
        var problems = FindDrift(callers.Keys.ToList(), IsEngineType, new Dictionary<string, string>());

        Assert.Single(problems);
        Assert.StartsWith("NEW CALLER", problems[0], StringComparison.Ordinal);
        Assert.Contains(nameof(FixtureCallsExecuteAsync), problems[0], StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-07 must-fire: a type calling ExecuteAppOnlyAsync is reported, also through an async iterator and a lambda")]
    public void MustFire_ExecuteAppOnlyAsyncCaller_IsReportedWhateverTheShape()
    {
        var direct = EngineCallers([typeof(FixtureCallsExecuteAppOnlyAsync)]);
        var iterator = EngineCallers(IlCallScan.WithNested(typeof(FixtureCallsExecuteInAsyncIterator)));
        var lambda = EngineCallers(IlCallScan.WithNested(typeof(FixtureCallsExecuteInLambda)));

        Assert.Equal(typeof(FixtureCallsExecuteAppOnlyAsync).FullName, Assert.Single(direct.Keys));
        Assert.Equal(typeof(FixtureCallsExecuteInAsyncIterator).FullName, Assert.Single(iterator.Keys));
        Assert.Equal(typeof(FixtureCallsExecuteInLambda).FullName, Assert.Single(lambda.Keys));
    }

    [Fact(DisplayName = "FR-07 must-fire: a call on the concrete engine type is reported too")]
    public void MustFire_CallOnTheImplementation_IsReported()
    {
        var callers = EngineCallers([typeof(FixtureCallsConcreteEngine)]);

        Assert.Equal(typeof(FixtureCallsConcreteEngine).FullName, Assert.Single(callers.Keys));
    }

    [Fact(DisplayName = "FR-07 must-fire: the scan reaches the real baseline callers (a scan that found nothing would only look green)")]
    public void MustFire_RealScan_FindsTheBaselineCallers()
    {
        var callers = EngineCallers(typeof(Program).Assembly.GetTypes());

        foreach (var entry in Baseline.Keys)
        {
            Assert.True(callers.ContainsKey(entry), $"The scan no longer finds a call to the engine from {entry}; fix the scan before trusting this guard, or remove the entry if the caller moved.");
        }
    }

    // =============================================================================================
    // Negative controls: stale and unexplained baseline entries
    // =============================================================================================

    [Fact(DisplayName = "FR-07 negative control: a stale baseline entry is reported by name, and an allowed engine type is not")]
    public void NegativeControl_StaleBaselineEntry_IsReported()
    {
        var found = new[] { "Some.Known.Caller", "Sprk.Bff.Api.Services.Ai.PlaybookOrchestrationService" };
        var baseline = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Some.Known.Caller"] = "still calls the engine until its task lands",
            ["Some.Moved.Caller"] = "has moved off the engine since the baseline was written",
        };

        var problems = FindDrift(found, IsEngineType, baseline);

        Assert.Single(problems);
        Assert.StartsWith("STALE BASELINE", problems[0], StringComparison.Ordinal);
        Assert.Contains("Some.Moved.Caller", problems[0], StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-07 negative control: a baseline entry with a short reason is reported by the reason check")]
    public void NegativeControl_ShortReason_IsReported()
    {
        var baseline = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Some.Caller"] = "legacy",
            ["Other.Caller"] = "moves with task 065 (pre-fill off the engine)",
        };

        Assert.Equal("Some.Caller", Assert.Single(UnexplainedEntries(baseline)));
        Assert.Empty(UnexplainedEntries(Baseline));
    }

    // =============================================================================================
    // Must-not-fire controls
    // =============================================================================================

    [Fact(DisplayName = "FR-07 must-not-fire: status, validate, cancel, history and detail calls, and an unrelated ExecuteAsync, report nothing")]
    public void MustNotFire_NonExecutionCallsAndUnrelatedExecuteAsync()
    {
        var callers = EngineCallers([typeof(FixtureCallsOtherEngineMembers), typeof(FixtureCallsUnrelatedExecuteAsync)]);

        Assert.Empty(callers);
    }

    [Fact(DisplayName = "FR-07 must-not-fire: the engine's own types and Services.Ai.Nodes executors are not callers; a lookalike name is")]
    public void MustNotFire_EngineOwnTypes_AreNotCallers()
    {
        var assembly = typeof(Program).Assembly;

        // Not vacuous: the engine types exist, and the Nodes namespace holds executors.
        foreach (var name in EngineTypes)
        {
            Assert.NotNull(assembly.GetType(name));
        }

        Assert.Contains(assembly.GetTypes(), t => t.Namespace is not null && (t.Namespace + ".").StartsWith(NodesNamespace, StringComparison.Ordinal));

        Assert.True(IsEngineType("Sprk.Bff.Api.Services.Ai.PlaybookOrchestrationService"));
        Assert.True(IsEngineType("Sprk.Bff.Api.Services.Ai.NullPlaybookOrchestrationService"));
        Assert.True(IsEngineType("Sprk.Bff.Api.Services.Ai.Nodes.AiCompletionNodeExecutor"));
        Assert.False(IsEngineType("Sprk.Bff.Api.Services.Ai.PlaybookOrchestrationServiceHelper"));
        Assert.False(IsEngineType("Sprk.Bff.Api.Services.Ai.NodesHelper"));
    }

    [Fact(DisplayName = "FR-07 must-not-fire: exactly the baseline callers (and nothing else) are found, so the sanctioned shape is silent")]
    public void MustNotFire_SanctionedShape_IsSilent()
    {
        var found = Baseline.Keys.Append("Sprk.Bff.Api.Services.Ai.PlaybookOrchestrationService").ToList();

        Assert.Empty(FindDrift(found, IsEngineType, Baseline));
    }

    // =============================================================================================
    // Machinery
    // =============================================================================================

    private static bool IsEngineType(string outermostFullName) =>
        EngineTypes.Contains(outermostFullName, StringComparer.Ordinal)
        || outermostFullName.StartsWith(NodesNamespace, StringComparison.Ordinal);

    private static bool IsEntryPoint(MethodBase target) =>
        EntryPointNames.Contains(target.Name, StringComparer.Ordinal)
        && target.DeclaringType is { } declaring
        && typeof(IPlaybookOrchestrationService).IsAssignableFrom(declaring);

    /// <summary>
    /// The call sites of the engine's entry points in <paramref name="types"/>, grouped by the OUTERMOST declaring type of the
    /// caller (closures and state machines belong to the type a reviewer reads): type full name to its call sites.
    /// </summary>
    private static SortedDictionary<string, List<string>> EngineCallers(IEnumerable<Type> types)
    {
        var callers = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var reference in IlCallScan.MethodReferences(types).Where(r => IsEntryPoint(r.Target)))
        {
            var owner = IlCallScan.Outermost(reference.Caller).FullName!;
            if (!callers.TryGetValue(owner, out var sites))
            {
                callers[owner] = sites = [];
            }

            sites.Add($"{IlCallScan.Describe(reference.CallerMethod)} -> {reference.Target.DeclaringType!.Name}.{reference.Target.Name}");
        }

        return callers;
    }

    /// <summary>
    /// The drift between the types that call the engine (<paramref name="found"/>) and the sanctioned set: a type that is neither
    /// an engine type nor in <paramref name="baseline"/> is a NEW CALLER; a baseline entry that is not among the callers is a
    /// STALE BASELINE.
    /// </summary>
    private static List<string> FindDrift(
        IReadOnlyCollection<string> found,
        Func<string, bool> isEngineType,
        IReadOnlyDictionary<string, string> baseline)
    {
        var problems = new List<string>();
        var foundSet = new HashSet<string>(found, StringComparer.Ordinal);

        foreach (var type in found.Where(t => !isEngineType(t) && !baseline.ContainsKey(t)))
        {
            problems.Add($"NEW CALLER: {type} calls IPlaybookOrchestrationService.ExecuteAsync / ExecuteAppOnlyAsync.");
        }

        foreach (var entry in baseline.Keys.Where(k => !foundSet.Contains(k)))
        {
            problems.Add($"STALE BASELINE: {entry} no longer calls the node engine (or the type is gone). Delete its Baseline entry.");
        }

        return problems;
    }

    private static string Describe(string problem, IReadOnlyDictionary<string, List<string>> callers)
    {
        var type = callers.Keys.FirstOrDefault(k => problem.Contains(k + " ", StringComparison.Ordinal));
        return type is null ? problem : problem + " Call sites: " + string.Join("; ", callers[type]);
    }

    private static List<string> UnexplainedEntries(IReadOnlyDictionary<string, string> baseline) =>
        baseline.Where(kv => kv.Value.Trim().Length < 20).Select(kv => kv.Key).ToList();
}

// =================================================================================================
// Fixtures for the controls. Their bodies are scanned, never run. They are top-level so that each is its own outermost
// type, which is how the real scan names a caller.
// =================================================================================================

internal sealed class FixtureCallsExecuteAsync
{
    public IAsyncEnumerable<PlaybookStreamEvent> Run(IPlaybookOrchestrationService engine, PlaybookRunRequest request, HttpContext http, CancellationToken ct) =>
        engine.ExecuteAsync(request, http, ct);
}

internal sealed class FixtureCallsExecuteAppOnlyAsync
{
    public IAsyncEnumerable<PlaybookStreamEvent> Run(IPlaybookOrchestrationService engine, PlaybookRunRequest request, CancellationToken ct) =>
        engine.ExecuteAppOnlyAsync(request, "tenant", ct);
}

internal sealed class FixtureCallsExecuteInAsyncIterator
{
    public async Task<int> Drain(IPlaybookOrchestrationService engine, PlaybookRunRequest request, CancellationToken ct)
    {
        var count = 0;
        await foreach (var unused in engine.ExecuteAppOnlyAsync(request, "tenant", ct))
        {
            count++;
        }

        return count;
    }
}

internal sealed class FixtureCallsExecuteInLambda
{
    public Func<IAsyncEnumerable<PlaybookStreamEvent>> Build(IPlaybookOrchestrationService engine, PlaybookRunRequest request, HttpContext http, CancellationToken ct) =>
        () => engine.ExecuteAsync(request, http, ct);
}

internal sealed class FixtureCallsConcreteEngine
{
    public IAsyncEnumerable<PlaybookStreamEvent> Run(PlaybookOrchestrationService engine, PlaybookRunRequest request, HttpContext http, CancellationToken ct) =>
        engine.ExecuteAsync(request, http, ct);
}

internal sealed class FixtureCallsOtherEngineMembers
{
    public async Task Run(IPlaybookOrchestrationService engine, Guid id, CancellationToken ct)
    {
        _ = await engine.GetRunStatusAsync(id, ct);
        _ = await engine.CancelAsync(id, ct);
        _ = await engine.ValidateAsync(id, ct);
        _ = await engine.GetRunHistoryAsync(id, 1, 20, null, ct);
        _ = await engine.GetRunDetailAsync(id, ct);
    }
}

internal interface IFixtureUnrelatedExecutor
{
    IAsyncEnumerable<int> ExecuteAsync(CancellationToken ct);
}

internal sealed class FixtureCallsUnrelatedExecuteAsync
{
    public IAsyncEnumerable<int> Run(IFixtureUnrelatedExecutor executor, CancellationToken ct) => executor.ExecuteAsync(ct);
}
