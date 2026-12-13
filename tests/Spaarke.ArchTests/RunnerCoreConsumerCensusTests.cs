using System.Reflection;
using Spaarke.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// NO THIRD RUNNER: the <c>sprk_processingjob</c> writer census (spaarke-ai-platform-consolidation-r1 task 063; design
/// <c>notes/task-063-design.md</c> §5 "New tests"; FR-25, ADR-052 "no third host", ADR-036 "job type 7 reused"). Drafted in 063a with
/// today's writers; 063j makes it final once the core has consumers.
/// </summary>
/// <remarks>
/// <para><b>Two pinned sets, read from the BFF's IL</b> (types are their outermost declaring type, so a lambda or a state machine
/// counts for the type it is written in):</para>
/// <list type="number">
/// <item><see cref="ClaimWriters"/>, the "no third runner" set: a type that constructs <c>DurableRunRowStore&lt;&gt;</c> (by name,
/// so the census holds before the type exists), or that calls <c>UpdateIfRowVersionMatchesAsync</c> AND loads the string
/// <c>"sprk_processingjob"</c>. A row-version-conditional write on the job table is what a durable runner's claim and fenced write
/// are made of; the runner core (063b on) is meant to be the only new one. Everyone else that needs a durable run uses the core.</item>
/// <item><see cref="TableWriters"/>, everything that writes the table today: the claim writers, a type that calls an
/// <see cref="IGenericEntityService"/> create, update, upsert or delete AND loads <c>"sprk_processingjob"</c>, and every caller of
/// <see cref="IProcessingJobService"/>'s create or update (the Office job rows, types 0-6). Every generic write path refuses the
/// table (<c>RecordTableRules</c>: <c>CreatedOnlyByItsWriter</c>), so these typed writers are its only writers.</item>
/// </list>
/// <para>Both are exact and shrink-only; an entry no type needs fails as stale. Every entry carries its reason.</para>
/// <para><b>Limits.</b> The table must reach the call as a string literal or a <c>const</c> (both are one <c>ldstr</c>); a table
/// name read from a <c>static readonly</c> field, data or configuration, a write through another assembly, and reflection are not
/// seen (K1). The onboarding stage runs (job type 8, spaarke-data-onboarding-r1's <c>OnboardingStageRunCreator</c>) joined the BFF
/// at the data-onboarding master merge and are listed as a table writer (a plain create, no claim).</para>
/// </remarks>
public sealed class RunnerCoreConsumerCensusTests
{
    internal const string JobTable = "sprk_processingjob";

    /// <summary>The generic run-row store of the runner core (063b), matched by name.</summary>
    internal const string RowStoreTypeName = "DurableRunRowStore`1";

    private static readonly IReadOnlySet<string> GenericWrites = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IGenericEntityService.CreateAsync),
        nameof(IGenericEntityService.UpdateAsync),
        nameof(IGenericEntityService.UpsertAsync),
        nameof(IGenericEntityService.UpdateIfRowVersionMatchesAsync),
        nameof(IGenericEntityService.BulkUpdateAsync),
        nameof(IGenericEntityService.BulkUpdateIfRowVersionsMatchAsync),
        nameof(IGenericEntityService.DeleteAsync),
    };

    private static readonly IReadOnlySet<string> ProcessingJobWrites = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IProcessingJobService.CreateProcessingJobAsync),
        nameof(IProcessingJobService.UpdateProcessingJobAsync),
    };

    private const string IntakeRunStore =
        "Sprk.Bff.Api.Services.Intake.IntakeRunStore";

    private const string IntakeRunStoreReason =
        "intake's run row (job type 7): claim, fenced write, external result, stop, redrive (ADR-004 A1 §4, ADR-052). 063c delegates its "
        + "conditional writes to the runner core; it keeps the request writes and stays listed while it holds any";

    private const string RunRecorder = "Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder";

    private const string RunRecorderReason =
        "the rules engine's run record (job type 9, spaarke-rules-engine-r1 task 401, ADR-017): one row per rules.evaluate, conditional "
        + "status writes; a single-step record, not a multi-step run (no continuation, NoThirdDurableHostGuardTests)";

    private const string CoreRowStore = "Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunRowStore`1";

    private const string CoreRowStoreReason =
        "the runner core's row store (task 063b, FR-25, ADR-052): THE durable run claim and fenced writes on job type 7, extracted from "
        + "IntakeRunStore byte for byte; intake (063c) and generic runs (063e+) reach the table through it, never with their own claim";

    private const string RecordOwnershipResolver = "Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver";

    private const string RecordOwnershipResolverReason =
        "FALSE POSITIVE, owner decision 2026-12-13 (data-onboarding master merge): the class names sprk_processingjob only as a table in "
        + "ImportBatchFilingLookups (the stage run's filing lookup to its import batch, task 036a), never as a write target; its generic "
        + "and row-version writes (PutBackFilingAsync, the re-file) write the filed rows, and every generic path refuses sprk_processingjob";
    /// <summary>The claim writers (see the type remarks), exact. 063b added the runner core's row store.</summary>
    internal static readonly IReadOnlyDictionary<string, string> ClaimWriters = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [CoreRowStore] = CoreRowStoreReason,
        [IntakeRunStore] = IntakeRunStoreReason,
        [RunRecorder] = RunRecorderReason,
        [RecordOwnershipResolver] = RecordOwnershipResolverReason,
    };

    /// <summary>Every writer of the table (see the type remarks), exact.</summary>
    internal static readonly IReadOnlyDictionary<string, string> TableWriters = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [CoreRowStore] = CoreRowStoreReason,
        [IntakeRunStore] = IntakeRunStoreReason,
        [RunRecorder] = RunRecorderReason,
        [RecordOwnershipResolver] = RecordOwnershipResolverReason,
        ["Sprk.Bff.Api.Services.Onboarding.OnboardingStageRunCreator"] =
            "the onboarding stage run (job type 8, spaarke-data-onboarding-r1 task 036b): the only create of a stage run, one plain "
            + "IGenericEntityService create owned from its import batch; no row-version claim (adopt and complete are in Spaarke.Dataverse)",
        ["Sprk.Bff.Api.Services.Office.OfficeJobStatusService"] =
            "the Office save's job record (job types 0-6, FR-06b): creates the row and records each transition through IProcessingJobService",
        ["Sprk.Bff.Api.Workers.Office.IndexingWorkerHostedService"] =
            "the Office indexing worker's job transitions (job type Indexing) through IProcessingJobService",
        ["Sprk.Bff.Api.Workers.Office.ProfileSummaryWorker"] =
            "the Office profile-summary worker's job transitions (job type ProfileSummary) through IProcessingJobService",
        ["Sprk.Bff.Api.Workers.Office.UploadFinalizationWorker"] =
            "the Office upload-finalization worker's job transitions (DocumentSave/EmailSave) through IProcessingJobService",
    };

    // =============================================================================================
    // The census
    // =============================================================================================

    [Fact(DisplayName = "Task 063a (draft): only the pinned types write sprk_processingjob conditionally (no third runner)")]
    public void BffAssembly_ClaimWriters_AreExactlyThePinnedList()
    {
        var census = Census(typeof(Program).Assembly.GetTypes());
        var problems = Drift(census.ClaimWriters, ClaimWriters);

        Assert.True(
            problems.Count == 0,
            "A row-version-conditional write on sprk_processingjob is a durable runner's claim. Multi-step durable work runs on the runner "
            + "core (Services/Ai/DurableWorkflows/Runner, job type 7 with sprk_harnesskey; FR-25, ADR-052: no third host), not on its own "
            + "If-Match claim. A new entry needs the owner's decision and a reason.\n" + string.Join("\n", problems));
        Assert.Contains(IntakeRunStore, census.ClaimWriters.Keys);
        Assert.Contains(CoreRowStore, census.ClaimWriters.Keys);
    }

    [Fact(DisplayName = "Task 063a (draft): the writers of sprk_processingjob are exactly the pinned typed writers")]
    public void BffAssembly_TableWriters_AreExactlyThePinnedList()
    {
        var census = Census(typeof(Program).Assembly.GetTypes());
        var problems = Drift(census.TableWriters, TableWriters);

        Assert.True(
            problems.Count == 0,
            "sprk_processingjob is written only by its typed writers (RecordTableRules: CreatedOnlyByItsWriter). A new writer needs a "
            + "reason; a durable run uses the runner core.\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 063a: every census entry names a reason, and every claim writer is a table writer")]
    public void Census_EveryEntry_HasAReason()
    {
        Assert.All(ClaimWriters.Concat(TableWriters), kv => Assert.True(kv.Value.Trim().Length >= 20, $"{kv.Key} needs a written reason."));
        Assert.All(ClaimWriters.Keys, k => Assert.Contains(k, TableWriters.Keys));
    }

    // =============================================================================================
    // Must fire / must not fire
    // =============================================================================================

    [Fact(DisplayName = "Task 063a must-fire: a planted handler with its own If-Match claim on sprk_processingjob is reported as a claim writer")]
    public void Census_PlantedClaimHandler_IsReported()
    {
        var census = Census(FixtureTypes());

        Assert.Contains(typeof(RunnerCoreFixtures.JobTableCensus.PlantedClaimJobHandler).FullName!, census.ClaimWriters.Keys);
        Assert.Contains(typeof(RunnerCoreFixtures.JobTableCensus.PlantedClaimJobHandler).FullName!, census.TableWriters.Keys);
        Assert.Contains(Drift(census.ClaimWriters, ClaimWriters), p => p.StartsWith("NEW", StringComparison.Ordinal)
                                                                       && p.Contains(nameof(RunnerCoreFixtures.JobTableCensus.PlantedClaimJobHandler), StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 063a must-fire: a planted type that builds its own DurableRunRowStore<> is reported as a claim writer")]
    public void Census_PlantedRowStoreConstruction_IsReported()
    {
        var census = Census(FixtureTypes());

        Assert.Contains(typeof(RunnerCoreFixtures.JobTableCensus.PlantedRowStoreConsumer).FullName!, census.ClaimWriters.Keys);
    }

    [Fact(DisplayName = "Task 063a must-fire: a planted plain create of a job row and a planted IProcessingJobService writer are table writers")]
    public void Census_PlantedPlainWriters_AreTableWriters()
    {
        var census = Census(FixtureTypes());

        Assert.Contains(typeof(RunnerCoreFixtures.JobTableCensus.PlantedJobRowCreator).FullName!, census.TableWriters.Keys);
        Assert.DoesNotContain(typeof(RunnerCoreFixtures.JobTableCensus.PlantedJobRowCreator).FullName!, census.ClaimWriters.Keys);
        Assert.Contains(typeof(RunnerCoreFixtures.JobTableCensus.PlantedOfficeJobWriter).FullName!, census.TableWriters.Keys);
    }

    [Fact(DisplayName = "Task 063a must-not-fire: an If-Match write on another table, and a type that only reads sprk_processingjob, are not writers")]
    public void Census_OtherTableAndReadOnly_AreNotReported()
    {
        var census = Census(FixtureTypes());
        var silent = new[]
        {
            typeof(RunnerCoreFixtures.JobTableCensus.OtherTableClaimWriter).FullName!,
            typeof(RunnerCoreFixtures.JobTableCensus.JobTableReader).FullName!,
        };

        Assert.DoesNotContain(census.TableWriters.Keys, silent.Contains);
        Assert.DoesNotContain(census.ClaimWriters.Keys, silent.Contains);
    }

    // =============================================================================================
    // The scan
    // =============================================================================================

    internal sealed record JobTableCensus(IReadOnlyDictionary<string, string> ClaimWriters, IReadOnlyDictionary<string, string> TableWriters);

    /// <summary>The claim writers and table writers among <paramref name="types"/>, by outermost type, with the evidence.</summary>
    internal static JobTableCensus Census(IEnumerable<Type> types)
    {
        var all = types.ToList();
        var namesTable = IlCallScan.StringLoads(all)
            .Where(s => s.Value == JobTable)
            .Select(s => IlCallScan.Outermost(s.Caller).FullName!)
            .ToHashSet(StringComparer.Ordinal);

        var claim = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var table = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (caller, method, target) in IlCallScan.MethodReferences(all))
        {
            var owner = IlCallScan.Outermost(caller).FullName!;
            var where = $"{IlCallScan.SourceMethodName(caller, method)} -> {target.DeclaringType?.Name}.{target.Name}";

            if (target is ConstructorInfo && target.DeclaringType is { IsGenericType: true } generic
                && generic.GetGenericTypeDefinition().Name == RowStoreTypeName)
            {
                claim.TryAdd(owner, where);
                table.TryAdd(owner, where);
            }
            else if (target.Name == nameof(IGenericEntityService.UpdateIfRowVersionMatchesAsync) && namesTable.Contains(owner))
            {
                claim.TryAdd(owner, where);
                table.TryAdd(owner, where);
            }
            else if ((GenericWrites.Contains(target.Name) && namesTable.Contains(owner) && IsEntityService(target.DeclaringType))
                     || (ProcessingJobWrites.Contains(target.Name) && IsJobService(target.DeclaringType)))
            {
                table.TryAdd(owner, where);
            }
        }

        return new JobTableCensus(claim, table);
    }

    private static bool IsEntityService(Type? type) =>
        type is not null && (type == typeof(IGenericEntityService) || typeof(IGenericEntityService).IsAssignableFrom(type));

    private static bool IsJobService(Type? type) =>
        type is not null && (type == typeof(IProcessingJobService) || typeof(IProcessingJobService).IsAssignableFrom(type));

    /// <summary>Found but not pinned (<c>NEW</c>, with the evidence), and pinned but not found (<c>STALE</c>).</summary>
    internal static List<string> Drift(IReadOnlyDictionary<string, string> found, IReadOnlyDictionary<string, string> pinned) =>
        found.Where(f => !pinned.ContainsKey(f.Key)).Select(f => $"NEW {f.Key} ({f.Value})")
            .Concat(pinned.Keys.Where(k => !found.ContainsKey(k)).Select(k => $"STALE {k}: it no longer writes the table; delete the entry"))
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IEnumerable<Type> FixtureTypes() =>
        typeof(RunnerCoreConsumerCensusTests).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(RunnerCoreFixtures.JobTableCensus.PlantedClaimJobHandler).Namespace);
}
