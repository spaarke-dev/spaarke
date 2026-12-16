using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 062 (uac-r2 rulings 2026-12-15 Q1-4 and 2026-12-16 1a/1d): the fixed-body, app-only creating-Action writer is
/// pinned. Two rules, IL scan of <c>Sprk.Bff.Api</c> (task 023's scan reused, as <see cref="IpWizardRunJobWriterGuardTests"/>).
/// <list type="number">
/// <item><b>One caller.</b> <c>IpCreatingActionWriter.WriteAsync</c> is referenced only by <c>IpCreatingActionRaiser.RaiseAsync</c>, which
/// calls it after the acting user's AppendTo check on the right passed and with a spec built from its own app-only read of the right; no
/// endpoint, job or other service writes a creating Action as the application through it.</item>
/// <item><b>Its Dataverse members are pinned.</b> The writer references only <c>RetrieveMultipleAsync</c>, <c>CreateAsync</c> and
/// <c>GetCurrentIdentityIdAsync</c> of <c>IGenericEntityService</c> (it reads the row at the Action's id, creates the Action, and asks who it
/// is for the identity filter; never an update, upsert or delete), and the raiser only <c>RetrieveMultipleAsync</c> (it reads the right and
/// the filing type's code; its one write is the writer's).</item>
/// </list>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI). Not covered: reflection and <c>dynamic</c> (code review).
/// </summary>
/// <remarks>
/// <b>Maintenance.</b> A new caller of the writer, or a new Dataverse member for either type, needs uac-r2's sign-off and the reason in a comment
/// here. The engine-backed gateway (<c>RulesEngineIpGateway</c>, rules-engine task 412) calls the engine, never this writer.
/// </remarks>
public class IpCreatingActionWriterGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    private const string Entities = "Spaarke.Dataverse.IGenericEntityService";
    internal const string Writer = "Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionWriter";
    internal const string Raiser = "Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser";

    internal static readonly MemberSig WriteAsync = Sig(Writer, "WriteAsync", "Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionSpec", Ct);

    /// <summary>The raiser's one method that checks, writes and raises.</summary>
    internal static readonly MemberSig RaiserRaise = Sig(Raiser, "RaiseAsync",
        "System.Guid", "Sprk.Bff.Api.Services.Ip.Engine.IpBaseDatesBefore", "System.String", Ct);

    /// <summary>uac-r2 ruling Q1-4: the writer's only caller is the raiser.</summary>
    internal static readonly IReadOnlySet<MemberSig> WriterCallers = new HashSet<MemberSig> { RaiserRaise };

    /// <summary>The <c>IGenericEntityService</c> members each type may reference (by name).</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> DataverseMembers = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        [Writer] = new HashSet<string>(StringComparer.Ordinal) { "RetrieveMultipleAsync", "CreateAsync", "GetCurrentIdentityIdAsync" },
        [Raiser] = new HashSet<string>(StringComparer.Ordinal) { "RetrieveMultipleAsync" },
    };

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpCreatingActionWriterGuardControlFixtures).Assembly.Location);

    private const string Fixtures = "Spaarke.ArchTests.IpCreatingActionWriterGuardControlFixtures";

    // =====================================================================================
    // The real assembly (must not fire)
    // =====================================================================================

    [Fact(DisplayName = "IP creating Action: the app-only writer is called only by the raiser")]
    public void TheWriterIsCalledOnlyByTheRaiser()
    {
        using var module = Bff();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), WriteAsync, WriterCallers, callers: module);
        problems.AddRange(DeclarationProblems(module, WriteAsync, "pinned target"));
        problems.AddRange(DeclarationProblems(module, RaiserRaise, "pinned caller"));

        Assert.True(problems.Count == 0, "uac-r2 ruling Q1-4: a right's creating Action is written as the application only by the raiser:\n  "
                                         + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP creating Action: the writer and the raiser use only their pinned Dataverse members")]
    public void TheWriterAndTheRaiserUseOnlyTheirPinnedDataverseMembers()
    {
        using var module = Bff();
        var references = References(module);

        var problems = IpWizardRunJobWriterGuardTests.DataverseProblems(references, DataverseMembers);
        foreach (var type in DataverseMembers.Keys)
        {
            if (module.GetType(type) is null)
                problems.Add($"{type} is gone (renamed? update the guard)");
        }

        // Must-fire sanity on the real assembly: the writer does create, and the raiser does read, so the scan sees them.
        if (!references.Any(r => r.Outer == Writer && r.TargetType == Entities && r.TargetName == "CreateAsync"))
            problems.Add($"{Writer} never references {Entities}.CreateAsync (the scan no longer sees the writer? update the guard)");
        if (!references.Any(r => r.Outer == Raiser && r.TargetType == Entities && r.TargetName == "RetrieveMultipleAsync"))
            problems.Add($"{Raiser} never references {Entities}.RetrieveMultipleAsync (the scan no longer sees the raiser? update the guard)");

        Assert.True(problems.Count == 0, "uac-r2 ruling Q1: the creating-Action writer is fixed-body:\n  " + string.Join("\n  ", problems));
    }

    // =====================================================================================
    // Controls
    // =====================================================================================

    [Fact(DisplayName = "IP creating Action guard control (must fire): a writer call outside the raiser")]
    public void FiresOnAWriterCallOutsideTheRaiser()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteAsync, WriterCallers);

        Assert.Contains(problems, p => p.StartsWith($"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ForeignWrite)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP creating Action guard control (must not fire): the allowed caller passes")]
    public void AnAllowedWriterCallerPasses()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpCreatingActionWriterGuardControlFixtures.ForeignWrite), Writer, "Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionSpec"),
        };

        Assert.Empty(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteAsync, allowed, callers: module));
    }

    [Theory(DisplayName = "IP creating Action guard control (must fire): a Dataverse member outside the pinned set")]
    [InlineData(nameof(IpCreatingActionWriterGuardControlFixtures.Update), "UpdateAsync")]
    [InlineData(nameof(IpCreatingActionWriterGuardControlFixtures.Upsert), "UpsertAsync")]
    [InlineData(nameof(IpCreatingActionWriterGuardControlFixtures.Delete), "DeleteAsync")]
    public void FiresOnAnUnpinnedDataverseMember(string fixture, string member)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { [Fixtures] = DataverseMembers[Writer] };

        Assert.Contains(IpWizardRunJobWriterGuardTests.DataverseProblems(references, allowed),
            p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal) && p.Contains($"::{member}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP creating Action guard control (must not fire): the pinned Dataverse members pass")]
    public void ThePinnedDataverseMembersPass()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { [Fixtures] = DataverseMembers[Writer] };
        Assert.Contains(references, r => r.Source.Contains("::" + nameof(IpCreatingActionWriterGuardControlFixtures.ReadAndCreate) + "(", StringComparison.Ordinal)
                                         && r.TargetType == Entities);

        Assert.DoesNotContain(IpWizardRunJobWriterGuardTests.DataverseProblems(references, allowed),
            p => p.StartsWith($"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ReadAndCreate)}(", StringComparison.Ordinal));
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpCreatingActionWriterGuardTests"/>: never called. They live in the test assembly, so they are not
/// violations (the rules scan <c>Sprk.Bff.Api</c>).</summary>
internal static class IpCreatingActionWriterGuardControlFixtures
{
    internal static Task<IpCreatingActionWriteResult> ForeignWrite(IpCreatingActionWriter writer, IpCreatingActionSpec spec) =>
        writer.WriteAsync(spec, CancellationToken.None);

    internal static Task Update(Spaarke.Dataverse.IGenericEntityService entities) =>
        entities.UpdateAsync("sprk_event", System.Guid.Empty, [], CancellationToken.None);

    internal static Task Upsert(Spaarke.Dataverse.IGenericEntityService entities) =>
        entities.UpsertAsync(new Microsoft.Xrm.Sdk.Entity("sprk_event"), CancellationToken.None);

    internal static Task Delete(Spaarke.Dataverse.IGenericEntityService entities) =>
        entities.DeleteAsync("sprk_event", System.Guid.Empty, CancellationToken.None);

    internal static async Task ReadAndCreate(Spaarke.Dataverse.IGenericEntityService entities)
    {
        await entities.RetrieveMultipleAsync(new Microsoft.Xrm.Sdk.Query.QueryExpression("sprk_event"), CancellationToken.None);
        await entities.CreateAsync(new Microsoft.Xrm.Sdk.Entity("sprk_event"), CancellationToken.None);
        await entities.GetCurrentIdentityIdAsync(CancellationToken.None);
    }
}
