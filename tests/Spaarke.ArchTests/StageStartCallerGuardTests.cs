extern alias OnboardingJobHost;

using Spaarke.Dataverse.Onboarding;
using Xunit;
using ExtractStage = OnboardingJobHost::Sprk.Onboarding.Job.Stages.Extract.ExtractStage;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 042 (agreed with uac-r2, 2026-12-30): starting a stage is the BFF's. The methods that move a batch to
/// Staged for a start and that close a run (<see cref="ImportBatchStore.StageForStartAsync"/>, <see cref="ImportBatchStageRuns.CloseOpenAsync"/>,
/// <see cref="ImportBatchStageRuns.CloseUnstartedAsync"/>) are called by the listed types only, and the person who starts
/// (<see cref="IImportBatchStageStarter"/>) is given by the listed types only; none of them is the onboarding job's. With
/// <see cref="StageForRunCallerGuardTests"/> these are the two ways into Staged: <c>TransitionAsync</c> refuses that target.
/// </summary>
/// <remarks>
/// The scan reads the compiled code (<see cref="IlCallScan"/>) of every production assembly that can see the store. <b>Known limits.</b> A call
/// by reflection is not seen. Enforced by: this guard (ArchTests in CI and the Stop hook), with must-fire and must-not-fire controls.
/// </remarks>
public class StageStartCallerGuardTests
{
    /// <summary>The types that may start a stage. Task 042's start service is the first; until it is there, nobody is.</summary>
    private static readonly string[] AllowedCallers = [];

    private static readonly string[] AllowedStarters = [];

    private static readonly (Type Owner, string Method)[] Guarded =
    [
        (typeof(ImportBatchStore), nameof(ImportBatchStore.StageForStartAsync)),
        (typeof(ImportBatchStageRuns), nameof(ImportBatchStageRuns.CloseOpenAsync)),
        (typeof(ImportBatchStageRuns), nameof(ImportBatchStageRuns.CloseUnstartedAsync)),
    ];

    private static IReadOnlyList<Type> Production { get; } =
        [.. EventWriterOnlyColumnsRefusalOnlyGuardTests.ProductionAssemblies.SelectMany(a => a.GetTypes())];

    /// <summary>The detector: each outermost type that calls one of the methods.</summary>
    private static IReadOnlyList<string> Callers(IEnumerable<Type> types) =>
        [.. IlCallScan.MethodReferences(types)
            .Where(r => Guarded.Any(g => r.Target.Name == g.Method && g.Owner.IsAssignableFrom(r.Target.DeclaringType)))
            .Select(r => IlCallScan.Outermost(r.Caller).FullName!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    /// <summary>The detector: each type that can stand for the person who starts.</summary>
    private static IReadOnlyList<string> Starters(IEnumerable<Type> types) =>
        [.. types.Where(t => t != typeof(IImportBatchStageStarter) && typeof(IImportBatchStageStarter).IsAssignableFrom(t))
            .Select(t => t.FullName!)
            .Order(StringComparer.Ordinal)];

    [Fact(DisplayName = "Task 042: only the listed types move a batch to Staged for a start or close a run")]
    public void OnlyTheListedTypes_StartAStage() => Assert.Equal(AllowedCallers, Callers(Production));

    [Fact(DisplayName = "Task 042: only the listed types give the person who starts a stage, and none is the job's")]
    public void OnlyTheListedTypes_GiveTheStarter()
    {
        Assert.Equal(AllowedStarters, Starters(Production));

        var job = typeof(ExtractStage).Assembly.GetTypes();
        Assert.Contains(typeof(ExtractStage), Production); // the scan reads the job
        Assert.DoesNotContain(job.Select(t => t.FullName!), name => AllowedCallers.Contains(name) || AllowedStarters.Contains(name));
    }

    [Fact(DisplayName = "Task 042 guard control (must fire): each method called directly, in a lambda and through a derived type, and a starter")]
    public void Control_AnotherCaller_IsFound()
    {
        Type[] fixtures =
        [
            typeof(StageStartControlDirectCall), typeof(StageStartControlInALambda), typeof(StageStartControlUnstarted),
            typeof(StageStartControlDerivedStore),
        ];

        Assert.Equal(fixtures.Select(t => t.FullName!).Order(StringComparer.Ordinal), Callers(fixtures.SelectMany(IlCallScan.WithNested)));
        Assert.Equal([typeof(StageStartControlStarter).FullName!], Starters([typeof(StageStartControlStarter), typeof(StageStartControlOtherUses)]));
    }

    [Fact(DisplayName = "Task 042 guard control (must not fire): the rule, the reads, the job's own move and close, and the methods' names")]
    public void Control_OtherUses_AreNotFound() => Assert.Empty(Callers(IlCallScan.WithNested(typeof(StageStartControlOtherUses))));
}

// Compiled control fixtures. Top-level types (the scan attributes nested types to their outermost one). Never run; only their IL is read.

internal sealed class StageStartControlStarter : IImportBatchStageStarter
{
    public Guid SystemUserId => Guid.Empty;
}

internal static class StageStartControlDirectCall
{
    internal static async Task<bool> Run(ImportBatchStore store, ImportBatchSnapshot batch, IImportBatchStageStarter starter) =>
        (await store.StageForStartAsync(batch, ImportBatchStageRuns.MapStage, starter, false, CancellationToken.None)).Succeeded;
}

internal static class StageStartControlInALambda
{
    internal static Func<ImportBatchOpenRun, Task> Run(ImportBatchStageRuns runs) => run => runs.CloseOpenAsync(run, "CODE", CancellationToken.None);
}

internal static class StageStartControlUnstarted
{
    internal static Task Run(ImportBatchStageRuns runs, Guid id) => runs.CloseUnstartedAsync(id, id, "CODE", CancellationToken.None);
}

internal abstract class StageStartControlDerivedStore() : ImportBatchStore(null!, null!, null!)
{
    public override Task<ImportBatchTransitionResult> StageForStartAsync(
        ImportBatchSnapshot snapshot, string stage, IImportBatchStageStarter starter, bool voidApproval, CancellationToken ct) =>
        base.StageForStartAsync(snapshot, stage, starter, voidApproval, ct);
}

internal static class StageStartControlOtherUses
{
    internal static async Task<string> Run(ImportBatchStore store, ImportBatchStageRuns runs, ImportBatchSnapshot batch, ImportBatchAdoptedRun run)
    {
        await store.StageForRunAsync(batch, run, new HashSet<string>(), CancellationToken.None);
        await runs.ReadBatchRunsAsync(batch.Id, CancellationToken.None);
        await runs.CompleteAsync(run.RunId, batch.Id, ImportBatchStageRunOutcome.Completed, null, CancellationToken.None);
        return ImportBatchStageStarts.Check(ImportBatchStageRuns.MapStage, batch.Status, false) == ImportBatchStageStartCheck.Allowed
            ? nameof(ImportBatchStore.StageForStartAsync) : nameof(ImportBatchStageRuns.CloseOpenAsync);
    }
}
