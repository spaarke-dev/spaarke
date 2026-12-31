using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 037b slice b3a (uac-r2 b3a ruling 1a): the family wizard run job's pinned writer family. Two rules, IL scan of
/// <c>Sprk.Bff.Api</c> (task 023's scan reused).
/// <list type="number">
/// <item><b>The app-only link writer has one caller.</b> <c>IpWizardLinkWriter.WriteAsync</c> is referenced only by the run-completion job
/// (<c>IpWizardRunCompletionJobHandler.CompleteAsync</c>), which hands it the run row as the run writer read it; no endpoint, no other job and
/// no other service writes links as the application through it.</item>
/// <item><b>The job and its writer touch Dataverse only as pinned.</b> The link writer references only <c>RetrieveMultipleAsync</c>,
/// <c>CreateAsync</c> and <c>GetCurrentIdentityIdAsync</c> of <c>IGenericEntityService</c> (it reads, creates links, and asks who it is for the
/// D3 rule; never an update, upsert, delete or transaction; the shared after-create step it awaits, <c>CoreAncestorAfterWriteRestamp</c>, #4948,
/// writes the stamp column only), and the job only <c>RetrieveMultipleAsync</c> (it reads the run's rights; its
/// writes go through the run writer, pinned by <see cref="IpWizardRunBindingGuardTests"/>, and the link writer).</item>
/// </list>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI). Not covered: reflection and <c>dynamic</c> (code review).
/// </summary>
/// <remarks>
/// <b>Maintenance.</b> A new caller of the link writer, or a new Dataverse member for either type, needs uac-r2's sign-off and the reason in a
/// comment here. A completed run raises no creating Action or rules trigger in R1 (owner decision 2026-12-15, task 037b b4: wizard members are
/// Planned), so no creating-Action writer joins this family (task 062 raises the Action from the single-right path, not from this job).
/// A <c>sprk_event</c> create from either type is also stopped by the create censuses (<c>RecordOwnerAssignmentCensusTests</c>, the registry
/// create guard), and the job's own Dataverse members are pinned above to <c>RetrieveMultipleAsync</c>.
/// </remarks>
public class IpWizardRunJobWriterGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    private const string Guid = "System.Guid";
    private const string Entities = "Spaarke.Dataverse.IGenericEntityService";
    internal const string LinkWriter = "Sprk.Bff.Api.Services.Ip.IpWizardLinkWriter";
    internal const string Job = "Sprk.Bff.Api.Services.Ip.IpWizardRunCompletionJobHandler";

    internal static readonly MemberSig WriteLinksAsync = Sig(LinkWriter, "WriteAsync",
        "Sprk.Bff.Api.Services.Ip.IpWizardRunRow", "System.Collections.Generic.IReadOnlyList`1<System.Guid>", Ct);

    /// <summary>The job's one method that writes the run's links, its members and its Completed status.</summary>
    internal static readonly MemberSig JobComplete = Sig(Job, "CompleteAsync",
        "Sprk.Bff.Api.Services.Jobs.JobContract", Guid, "Sprk.Bff.Api.Services.Ip.IpWizardRunWriter", "System.Diagnostics.Stopwatch", Ct);

    /// <summary>The job's final-delivery path: re-reads the run and writes it Failed with its reason.</summary>
    internal static readonly MemberSig JobFail = Sig(Job, "FailAsync", Guid, "Sprk.Bff.Api.Services.Ip.IpWizardRunWriter", Ct);

    /// <summary>uac-r2 b3a ruling 1a: the link writer's only caller is the run job.</summary>
    internal static readonly IReadOnlySet<MemberSig> LinkWriterCallers = new HashSet<MemberSig> { JobComplete };

    /// <summary>The <c>IGenericEntityService</c> members each type may reference (by name; every overload of a name is the same verb).</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> DataverseMembers = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        [LinkWriter] = new HashSet<string>(StringComparer.Ordinal) { "RetrieveMultipleAsync", "CreateAsync", "GetCurrentIdentityIdAsync" },
        [Job] = new HashSet<string>(StringComparer.Ordinal) { "RetrieveMultipleAsync" },
    };

    internal static List<string> DataverseProblems(IReadOnlyList<Reference> references, IReadOnlyDictionary<string, IReadOnlySet<string>> allowed) =>
        references
            .Where(r => allowed.ContainsKey(r.Outer) && r.TargetType == Entities && !allowed[r.Outer].Contains(r.TargetName))
            .Select(r => $"{r.Source} references {r.Target} ({r.Opcode}); {r.Outer} may use only {string.Join(", ", allowed[r.Outer])}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpWizardRunJobWriterGuardControlFixtures).Assembly.Location);

    private const string Fixtures = "Spaarke.ArchTests.IpWizardRunJobWriterGuardControlFixtures";

    // =====================================================================================
    // The real assembly (must not fire)
    // =====================================================================================

    [Fact(DisplayName = "IP wizard run job: the app-only link writer is called only by the run job")]
    public void TheLinkWriterIsCalledOnlyByTheRunJob()
    {
        using var module = Bff();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), WriteLinksAsync, LinkWriterCallers, callers: module);
        problems.AddRange(DeclarationProblems(module, WriteLinksAsync, "pinned target"));

        Assert.True(problems.Count == 0, "uac-r2 b3a ruling 1a: the run's links are written as the application only by the run job:\n  "
                                         + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP wizard run job: the job and its link writer use only their pinned Dataverse members")]
    public void TheJobAndItsWriterUseOnlyTheirPinnedDataverseMembers()
    {
        using var module = Bff();
        var references = References(module);

        var problems = DataverseProblems(references, DataverseMembers);
        foreach (var type in DataverseMembers.Keys)
        {
            if (module.GetType(type) is null)
                problems.Add($"{type} is gone (renamed? update the guard)");
        }

        // Must-fire sanity on the real assembly: the writer does create, and the job does read, so the scan sees them.
        if (!references.Any(r => r.Outer == LinkWriter && r.TargetType == Entities && r.TargetName == "CreateAsync"))
            problems.Add($"{LinkWriter} never references {Entities}.CreateAsync (the scan no longer sees the writer? update the guard)");
        if (!references.Any(r => r.Outer == Job && r.TargetType == Entities && r.TargetName == "RetrieveMultipleAsync"))
            problems.Add($"{Job} never references {Entities}.RetrieveMultipleAsync (the scan no longer sees the job? update the guard)");

        Assert.True(problems.Count == 0, "uac-r2 b3a ruling 1: the run job's writer family is fixed-body:\n  " + string.Join("\n  ", problems));
    }

    // =====================================================================================
    // Controls
    // =====================================================================================

    [Fact(DisplayName = "IP wizard run job guard control (must fire): a link-writer call outside the run job")]
    public void FiresOnALinkWriterCallOutsideTheJob()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteLinksAsync, LinkWriterCallers);

        Assert.Contains(problems, p => p.StartsWith($"{Fixtures}::{nameof(IpWizardRunJobWriterGuardControlFixtures.ForeignLinkWrite)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP wizard run job guard control (must not fire): the allowed caller passes")]
    public void AnAllowedLinkWriterCallerPasses()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpWizardRunJobWriterGuardControlFixtures.ForeignLinkWrite), LinkWriter, "Sprk.Bff.Api.Services.Ip.IpWizardRunRow"),
        };

        Assert.Empty(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteLinksAsync, allowed, callers: module));
    }

    [Theory(DisplayName = "IP wizard run job guard control (must fire): a Dataverse member outside the pinned set")]
    [InlineData(nameof(IpWizardRunJobWriterGuardControlFixtures.Update), "UpdateAsync")]
    [InlineData(nameof(IpWizardRunJobWriterGuardControlFixtures.Upsert), "UpsertAsync")]
    [InlineData(nameof(IpWizardRunJobWriterGuardControlFixtures.Delete), "DeleteAsync")]
    public void FiresOnAnUnpinnedDataverseMember(string fixture, string member)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { [Fixtures] = DataverseMembers[LinkWriter] };

        Assert.Contains(DataverseProblems(references, allowed), p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal)
                                                                    && p.Contains($"::{member}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP wizard run job guard control (must not fire): the pinned Dataverse members pass")]
    public void ThePinnedDataverseMembersPass()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { [Fixtures] = DataverseMembers[LinkWriter] };
        Assert.Contains(references, r => r.Source.Contains("::" + nameof(IpWizardRunJobWriterGuardControlFixtures.ReadAndCreate) + "(", StringComparison.Ordinal)
                                         && r.TargetType == Entities);

        Assert.DoesNotContain(DataverseProblems(references, allowed),
            p => p.StartsWith($"{Fixtures}::{nameof(IpWizardRunJobWriterGuardControlFixtures.ReadAndCreate)}(", StringComparison.Ordinal));
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpWizardRunJobWriterGuardTests"/>: never called. They live in the test assembly, so they are not
/// violations (the rules scan <c>Sprk.Bff.Api</c>).</summary>
internal static class IpWizardRunJobWriterGuardControlFixtures
{
    internal static Task<IpWizardLinkWriteResult> ForeignLinkWrite(IpWizardLinkWriter links, IpWizardRunRow run) =>
        links.WriteAsync(run, [], CancellationToken.None);

    internal static Task Update(Spaarke.Dataverse.IGenericEntityService entities) =>
        entities.UpdateAsync("sprk_iprightlink", System.Guid.Empty, [], CancellationToken.None);

    internal static Task Upsert(Spaarke.Dataverse.IGenericEntityService entities) =>
        entities.UpsertAsync(new Microsoft.Xrm.Sdk.Entity("sprk_iprightlink"), CancellationToken.None);

    internal static Task Delete(Spaarke.Dataverse.IGenericEntityService entities) =>
        entities.DeleteAsync("sprk_iprightlink", System.Guid.Empty, CancellationToken.None);

    internal static async Task ReadAndCreate(Spaarke.Dataverse.IGenericEntityService entities)
    {
        await entities.RetrieveMultipleAsync(new Microsoft.Xrm.Sdk.Query.QueryExpression("sprk_iprightlink"), CancellationToken.None);
        await entities.CreateAsync(new Microsoft.Xrm.Sdk.Entity("sprk_iprightlink"), CancellationToken.None);
        await entities.GetCurrentIdentityIdAsync(CancellationToken.None);
    }
}
