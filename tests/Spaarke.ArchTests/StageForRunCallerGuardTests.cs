extern alias OnboardingJobHost;

using Spaarke.Dataverse.Onboarding;
using Xunit;
using ExtractStage = OnboardingJobHost::Sprk.Onboarding.Job.Stages.Extract.ExtractStage;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 031 (agreed with uac-r2, 2026-12-26): <see cref="ImportBatchStore.StageForRunAsync"/> moves an import
/// batch to Staged without an acting person, so only the onboarding job's extract stage may call it. The BFF moves a batch to Staged with
/// the person who asks (<see cref="ImportBatchStore.StageForStartAsync"/>, <see cref="StageStartCallerGuardTests"/>).
/// </summary>
/// <remarks>
/// The scan reads the compiled code (<see cref="IlCallScan"/>) of every production assembly that can see the store; a call from a lambda, a
/// local function or a state machine counts for the type it is written in. <b>Known limits.</b> A call by reflection is not seen.
/// Enforced by: this guard (ArchTests in CI and the Stop hook), with a must-fire and a must-not-fire control.
/// </remarks>
public class StageForRunCallerGuardTests
{
    /// <summary>The detector: each outermost type that calls the method.</summary>
    private static IReadOnlyList<string> Callers(IEnumerable<Type> types) =>
        [.. IlCallScan.MethodReferences(types)
            .Where(r => r.Target.Name == nameof(ImportBatchStore.StageForRunAsync) && typeof(ImportBatchStore).IsAssignableFrom(r.Target.DeclaringType))
            .Select(r => IlCallScan.Outermost(r.Caller).FullName!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    [Fact(DisplayName = "Task 031: only the extract stage moves a batch to Staged without an acting person (StageForRunAsync)")]
    public void OnlyTheExtractStage_CallsStageForRun()
    {
        var callers = Callers(EventWriterOnlyColumnsRefusalOnlyGuardTests.ProductionAssemblies.SelectMany(a => a.GetTypes()));

        // Exactly this one: the scan sees the call that is allowed, and no other.
        Assert.Equal([typeof(ExtractStage).FullName!], callers);
    }

    [Fact(DisplayName = "Task 031 guard control (must fire): a direct call and a call in a lambda, through the store or a type derived from it")]
    public void Control_AnotherCaller_IsFound()
    {
        Type[] fixtures = [typeof(StageForRunControlDirectCall), typeof(StageForRunControlInALambda), typeof(StageForRunControlDerivedStore)];

        Assert.Equal(fixtures.Select(t => t.FullName!).Order(StringComparer.Ordinal), Callers(fixtures.SelectMany(IlCallScan.WithNested)));
    }

    [Fact(DisplayName = "Task 031 guard control (must not fire): the move with a person, the rule alone, and the method's name")]
    public void Control_OtherUsesOfTheStore_AreNotFound() =>
        Assert.Empty(Callers(IlCallScan.WithNested(typeof(StageForRunControlOtherUses))));
}

// Compiled control fixtures. Top-level types (the scan attributes nested types to their outermost one). Never run; only their IL is read.

internal static class StageForRunControlDirectCall
{
    internal static async Task<bool> Run(ImportBatchStore store, ImportBatchSnapshot batch, ImportBatchAdoptedRun run) =>
        (await store.StageForRunAsync(batch, run, new HashSet<string>(), CancellationToken.None)).Succeeded;
}

internal static class StageForRunControlInALambda
{
    internal static Func<ImportBatchSnapshot, Task> Run(ImportBatchStore store, ImportBatchAdoptedRun run) =>
        batch => store.StageForRunAsync(batch, run, new HashSet<string>(), CancellationToken.None);
}

internal abstract class StageForRunControlDerivedStore() : ImportBatchStore(null!, null!, null!)
{
    public override Task<ImportBatchTransitionResult> StageForRunAsync(
        ImportBatchSnapshot snapshot, ImportBatchAdoptedRun run, IReadOnlySet<string> provenColumns, CancellationToken ct) =>
        base.StageForRunAsync(snapshot, run, provenColumns, ct);
}

internal static class StageForRunControlOtherUses
{
    internal static async Task<string> Run(ImportBatchStore store, ImportBatchSnapshot batch, ImportBatchAdoptedRun run, Guid person)
    {
        await store.TransitionAsync(batch, ImportBatchStatus.Released, null, null, person, CancellationToken.None);
        return ImportBatchStore.MayStageForRun(batch, run, new HashSet<string>()) ? nameof(ImportBatchStore.StageForRunAsync) : string.Empty;
    }
}
