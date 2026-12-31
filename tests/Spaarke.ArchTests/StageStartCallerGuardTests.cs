extern alias OnboardingJobHost;

using System.Text.Json;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Onboarding;
using Xunit;
using ExtractStage = OnboardingJobHost::Sprk.Onboarding.Job.Stages.Extract.ExtractStage;
using JobInvocation = OnboardingJobHost::Sprk.Onboarding.Job.JobInvocation;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 042 (agreed with uac-r2, 2026-12-30): starting a stage is the BFF's. The methods that move a batch to
/// Staged for a start and that close a run (<see cref="ImportBatchStore.StageForStartAsync"/>, <see cref="ImportBatchStageRuns.CloseOpenAsync"/>,
/// <see cref="ImportBatchStageRuns.CloseUnstartedAsync"/>), and the call that starts the job in Azure
/// (<see cref="OnboardingJobStarter.StartAsync"/>), are called by the listed types only, and the person who starts
/// (<see cref="IImportBatchStageStarter"/>) is given by the listed types only; none of them is the onboarding job's. With
/// <see cref="StageForRunCallerGuardTests"/> these are the two ways into Staged: <c>TransitionAsync</c> refuses that target.
/// </summary>
/// <remarks>
/// The scan of callers reads the compiled code (<see cref="IlCallScan"/>) of every production assembly that can see the store. So that no code
/// writes the status past the store, the source files that name its column are listed too. <b>Known limits.</b> A call by reflection and a
/// column name built at run time are not seen. Enforced by: this guard (ArchTests in CI and the Stop hook), with must-fire and must-not-fire controls.
/// </remarks>
public class StageStartCallerGuardTests
{
    /// <summary>The types that may start a stage. An entry goes to uac-r2 first.</summary>
    private static readonly string[] AllowedCallers = [typeof(OnboardingStageStartService).FullName!];

    private static readonly string[] AllowedStarters = ["Sprk.Bff.Api.Services.Onboarding.OnboardingStageStarter"];

    private static readonly (Type Owner, string Method)[] Guarded =
    [
        (typeof(ImportBatchStore), nameof(ImportBatchStore.StageForStartAsync)),
        (typeof(ImportBatchStageRuns), nameof(ImportBatchStageRuns.CloseOpenAsync)),
        (typeof(ImportBatchStageRuns), nameof(ImportBatchStageRuns.CloseUnstartedAsync)),
        (typeof(OnboardingJobStarter), nameof(OnboardingJobStarter.StartAsync)),
    ];

    /// <summary>The server files that name the batch's status column. Two write it: the store, and the create service (Draft). The others
    /// declare, list or read it.</summary>
    private static readonly string[] StatusColumnFiles =
    [
        "src/server/api/Sprk.Bff.Api/Services/Onboarding/OnboardingBatchCreateService.cs",
        // Task 041: reads which batches are Released, for the Signal rules; it writes no batch.
        "src/server/api/Sprk.Bff.Api/Services/Signals/SignalEvaluationRun.cs",
        "src/server/shared/Spaarke.Dataverse/Bulk/BulkRecordWriter.cs",
        "src/server/shared/Spaarke.Dataverse/Bulk/BulkWriteResult.cs",
        "src/server/shared/Spaarke.Dataverse/Onboarding/ImportBatchSecuredColumns.cs",
        "src/server/shared/Spaarke.Dataverse/Onboarding/ImportBatchStatus.cs",
        "src/server/shared/Spaarke.Dataverse/Onboarding/ImportBatchStore.cs",
        "src/server/shared/Spaarke.Dataverse/Onboarding/MigrationGuard.cs",
    ];

    /// <summary>The detector: whether a source names the column, by its name or through the store's constant.</summary>
    private static bool NamesTheStatusColumn(string source) =>
        source.Contains(ImportBatchStore.StatusColumn, StringComparison.OrdinalIgnoreCase)
        || source.Contains(nameof(ImportBatchStore) + "." + nameof(ImportBatchStore.StatusColumn), StringComparison.Ordinal);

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

    [Fact(DisplayName = "Task 042: only the listed types move a batch to Staged for a start, close a run or start the job")]
    public void OnlyTheListedTypes_StartAStage() => Assert.Equal(AllowedCallers, Callers(Production));

    [Fact(DisplayName = "Task 042: only the listed types give the person who starts a stage, and none is the job's")]
    public void OnlyTheListedTypes_GiveTheStarter()
    {
        Assert.Equal(AllowedStarters, Starters(Production));

        var job = typeof(ExtractStage).Assembly.GetTypes();
        Assert.Contains(typeof(ExtractStage), Production); // the scan reads the job
        Assert.DoesNotContain(job.Select(t => t.FullName!), name => AllowedCallers.Contains(name) || AllowedStarters.Contains(name));
    }

    [Fact(DisplayName = "Task 042: only the listed files name the batch's status column, so no other code moves a batch to Staged")]
    public void OnlyTheListedFiles_NameTheStatusColumn() =>
        Assert.Equal(StatusColumnFiles, SourceScan.ServerSourceFiles()
            .Where(file => NamesTheStatusColumn(File.ReadAllText(file)))
            .Select(file => SourceScan.Relative(file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal));

    [Fact(DisplayName = "Task 042: the job reads the arguments of a start as the stage, the batch and the run they were made of")]
    public void TheJob_ReadsTheArgumentsOfAStart()
    {
        var (batch, run) = (Guid.NewGuid(), Guid.NewGuid());
        using var job = JsonDocument.Parse("""{"properties":{"template":{"containers":[{"name":"j","image":"i"}]}}}""");
        var parse = typeof(ExtractStage).Assembly.GetType("Sprk.Onboarding.Job.JobArguments", throwOnError: true)!.GetMethod("TryParse")!;

        foreach (var stage in ImportBatchStageStarts.Stages)
        {
            using var body = JsonDocument.Parse(OnboardingJobStarter.StartBody(job.RootElement, stage, batch, run, out _)!);
            var args = body.RootElement.GetProperty("containers")[0].GetProperty("args").EnumerateArray().Select(a => a.GetString()!).ToArray();
            object?[] call = [args, null, null];

            Assert.True((bool)parse.Invoke(null, call)!, (string?)call[2]);
            Assert.Equal(new JobInvocation(stage, batch, run.ToString("D")), call[1]);
        }
    }

    [Theory(DisplayName = "Task 042 guard control: a file that names the column is found; one that names another status column is not")]
    [InlineData("""fields["sprk_batchstatus"] = new OptionSetValue(100000001);""", true)]
    [InlineData("""{ "SPRK_BatchStatus": 100000001 }""", true)]
    [InlineData("fields[ImportBatchStore.StatusColumn] = value;", true)]
    [InlineData("fields[ImportBatchStageRuns.StatusColumn] = value;", false)]
    public void Control_TheStatusColumn(string source, bool isFound) => Assert.Equal(isFound, NamesTheStatusColumn(source));

    [Fact(DisplayName = "Task 042 guard control (must fire): each method called directly, in a lambda and through a derived type, and a starter")]
    public void Control_AnotherCaller_IsFound()
    {
        Type[] fixtures =
        [
            typeof(StageStartControlDirectCall), typeof(StageStartControlInALambda), typeof(StageStartControlUnstarted),
            typeof(StageStartControlDerivedStore), typeof(StageStartControlJobStart),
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

internal static class StageStartControlJobStart
{
    internal static Task Run(OnboardingJobStarter starter, Guid id) =>
        starter.StartAsync(ImportBatchStageRuns.MapStage, id, id, CancellationToken.None);
}

internal abstract class StageStartControlDerivedStore() : ImportBatchStore(null!, null!, null!)
{
    public override Task<ImportBatchTransitionResult> StageForStartAsync(
        ImportBatchSnapshot snapshot, string stage, IImportBatchStageStarter starter, bool voidApproval, CancellationToken ct) =>
        base.StageForStartAsync(snapshot, stage, starter, voidApproval, ct);
}

internal static class StageStartControlOtherUses
{
    internal static async Task<string> Run(ImportBatchStore store, ImportBatchStageRuns runs, ImportBatchSnapshot batch, ImportBatchAdoptedRun run,
        OnboardingJobStarter starter)
    {
        await starter.ReadExecutionAsync(run.RunId, CancellationToken.None);
        await store.StageForRunAsync(batch, run, new HashSet<string>(), CancellationToken.None);
        await runs.ReadBatchRunsAsync(batch.Id, CancellationToken.None);
        await runs.CompleteAsync(run.RunId, batch.Id, ImportBatchStageRunOutcome.Completed, null, CancellationToken.None);
        return ImportBatchStageStarts.Check(ImportBatchStageRuns.MapStage, batch.Status, false) == ImportBatchStageStartCheck.Allowed
            ? nameof(ImportBatchStore.StageForStartAsync) : nameof(ImportBatchStageRuns.CloseOpenAsync);
    }
}
