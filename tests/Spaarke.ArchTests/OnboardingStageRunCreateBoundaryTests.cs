using System.Reflection;
using System.Text.RegularExpressions;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Onboarding;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 036b round 2 (uac-r2 ruling 2026-12-08, FR-02, ADR-002 one owner): an onboarding stage run is created
/// ONLY by the BFF's <c>OnboardingStageRunCreator</c>, which resolves the run's owner itself through the ownership resolver over the
/// run's <c>sprk_importbatch</c> lookup. The job (<c>Sprk.Onboarding.Job</c>) adopts and completes a run through the shared
/// <c>ImportBatchStageRuns</c> and creates none, so it never decides an owner for one. Two properties are pinned: (1) nothing that creates a
/// run takes an owner or a team as a parameter, and the shared run store has no create at all; (2) the job's source names no run create.
/// </summary>
/// <remarks>
/// <para><b>Signal and limits.</b> (1) is reflection over the public members of both types; (2) is a source scan of the job project's
/// code text (comments stripped) for the creator, a processingjob construction and a run create helper. A create built through a
/// computed table name in the job is not seen here; the owner census (<c>RecordOwnerAssignmentCensusTests</c>) lists every real
/// <c>sprk_processingjob</c> create by file, so a second one fails there. Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class OnboardingStageRunCreateBoundaryTests
{
    private static readonly Regex OwnerParameter = new("owner|team", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// A run-create token: the creator; a processingjob entity built by <c>new Entity(...)</c> or a target-typed <c>new(...)</c> over the
    /// table literal or a <c>RunEntity</c> constant (qualified or not), or named by <c>LogicalName = ...</c>; or the create helper.
    /// </summary>
    private static readonly Regex RunCreate = new(
        @"\bOnboardingStageRunCreator\b"
        + @"|\bnew\s*(?:Entity\s*)?\(\s*(?:""sprk_processingjob""|(?:\w+\.)?RunEntity\b)"
        + @"|\bLogicalName\s*=\s*(?:""sprk_processingjob""|(?:\w+\.)?RunEntity\b)"
        + @"|\bCreateRunAsync\b",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>A Dataverse create call. It counts only in code that also names the run table (<see cref="RunTable"/>).</summary>
    private static readonly Regex CreateCall = new(@"\bCreate(?:Async)?\s*\(", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The run table, by literal or by a <c>RunEntity</c> constant.</summary>
    private static readonly Regex RunTable = new(@"""sprk_processingjob""|\bRunEntity\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static IEnumerable<MethodInfo> PublicMethods(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName);

    /// <summary>
    /// The public methods of <paramref name="type"/> that take a parameter naming an owner or a team. Constructors are not read: a
    /// dependency named <c>ownership</c> is the resolver, not a caller's choice of owner.
    /// </summary>
    internal static List<string> OwnerTakingMethods(Type type) =>
        PublicMethods(type)
            .Where(m => m.GetParameters().Any(p => OwnerParameter.IsMatch(p.Name ?? string.Empty)))
            .Select(m => $"{type.Name}.{m.Name}")
            .ToList();

    /// <summary>
    /// The number of run-create tokens in <paramref name="source"/>'s code (comments excluded): the <see cref="RunCreate"/> tokens, plus
    /// every create call in code that also names the run table (a <c>CreateAsync</c> of an entity whose table is set elsewhere in the file).
    /// </summary>
    internal static int RunCreates(string source)
    {
        var code = SourceScan.CodeText(source.Split('\n'));
        var creates = RunTable.IsMatch(code) ? CreateCall.Matches(code).Count : 0;
        return RunCreate.Matches(code).Count + creates;
    }

    [Fact(DisplayName = "Task 036b r2: no stage-run create takes an owner or a team as a parameter")]
    public void TheBffCreate_TakesNoOwner()
    {
        var creates = PublicMethods(typeof(OnboardingStageRunCreator)).Where(m => m.Name.StartsWith("Create", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(creates); // the creator moved or was renamed: re-point this test
        Assert.Empty(OwnerTakingMethods(typeof(OnboardingStageRunCreator)));
    }

    [Fact(DisplayName = "Task 036b r2: the shared run store has no create, and no member that takes an owner")]
    public void TheSharedRunStore_HasNoCreate_AndTakesNoOwner()
    {
        var creating = PublicMethods(typeof(ImportBatchStageRuns))
            .Where(m => Regex.IsMatch(m.Name, "^(Create|Start|Insert|Add)", RegexOptions.CultureInvariant))
            .Select(m => m.Name)
            .ToList();

        Assert.Empty(creating);
        Assert.Empty(OwnerTakingMethods(typeof(ImportBatchStageRuns)));
    }

    [Fact(DisplayName = "Task 036b r2: the onboarding job's code names no stage-run create")]
    public void TheJob_CreatesNoRun()
    {
        var jobRoot = Path.Combine(SourceScan.RepoRoot, "src", "server", "services", "Sprk.Onboarding.Job");
        Assert.True(Directory.Exists(jobRoot), "the job moved: re-point this test");

        var problems = Directory.EnumerateFiles(jobRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Select(f => (File: f, Count: RunCreates(File.ReadAllText(f))))
            .Where(x => x.Count > 0)
            .Select(x => $"{Path.GetRelativePath(SourceScan.RepoRoot, x.File)}: {x.Count} stage-run create reference(s); only the BFF's OnboardingStageRunCreator creates a run")
            .ToList();

        Assert.True(problems.Count == 0, "The job adopts and completes a run; it never creates one (uac-r2 2026-12-08):\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 036b r2 guard control (must fire): a creator reference, a processingjob construction and a create helper each count")]
    public void Control_RunCreateTokens_AreCounted()
    {
        Assert.Equal(1, RunCreates("var c = sp.GetRequiredService<OnboardingStageRunCreator>();"));
        Assert.Equal(1, RunCreates("var e = new Entity(\"sprk_processingjob\", id);"));
        Assert.Equal(1, RunCreates("var e = new Entity(ImportBatchStageRuns.RunEntity, id);"));
        Assert.Equal(1, RunCreates("await creator.CreateRunAsync(batch, stage, 1, person, ct);"));

        // Widened (036b review): an unqualified local constant, a target-typed new, and a LogicalName assignment are each a construction.
        Assert.Equal(1, RunCreates("var e = new Entity(RunEntity, id);"));
        Assert.Equal(1, RunCreates("Entity e = new(RunEntity, id);"));
        Assert.Equal(1, RunCreates("var e = new Entity { LogicalName = \"sprk_processingjob\" };"));

        // A CreateAsync in code that names the run table counts, wherever the table is named.
        Assert.Equal(1, RunCreates(
            "const string Table = \"sprk_processingjob\";\nvar e = new Entity(Table, id);\nawait entities.CreateAsync(e, ct);"));
        Assert.Equal(2, RunCreates("var e = new Entity(\"sprk_processingjob\", id);\nawait entities.CreateAsync(e, ct);"));

        // And the owner reflection bites: a method with an owner parameter is reported.
        Assert.Contains("Seeded.Create", OwnerTakingMethods(typeof(SeededOwnerTaker)).Select(m => m.Replace("SeededOwnerTaker", "Seeded")));
    }

    [Fact(DisplayName = "Task 036b r2 guard control (must not fire): adopt, complete, a comment or an unrelated entity are not a run create")]
    public void Control_NonCreates_AreNotCounted()
    {
        Assert.Equal(0, RunCreates("var r = await runs.AdoptAsync(runId, batchId, ct);"));
        Assert.Equal(0, RunCreates("await runs.CompleteAsync(runId, batchId, ImportBatchStageRunOutcome.Completed, null, ct);"));
        Assert.Equal(0, RunCreates("// the BFF's OnboardingStageRunCreator creates the run"));
        Assert.Equal(0, RunCreates("var e = new Entity(\"sprk_importbatch\", id);"));

        // Widened shapes must not over-reach: a create of another table in code that never names the run table, a read of the run
        // table with no create, and an identifier that merely contains RunEntity.
        Assert.Equal(0, RunCreates("var e = new Entity(\"sprk_importbatch\", id);\nawait entities.CreateAsync(e, ct);"));
        Assert.Equal(0, RunCreates("var row = await entities.RetrieveAsync(ImportBatchStageRuns.RunEntity, runId, cols, ct);"));
        Assert.Equal(0, RunCreates("var e = new Entity(RunEntityName, id);"));
        Assert.Empty(OwnerTakingMethods(typeof(SeededClean)));
    }

    // Reflection seeds for the controls above (never used by production code).
    private sealed class SeededOwnerTaker
    {
        public void Create(Guid ownerTeamId)
        {
        }
    }

    private sealed class SeededClean
    {
        public void Create(Guid batchId)
        {
        }
    }
}
