using Mono.Cecil;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (uac-r2, 2026-12-22): <c>CallerWriteAuthorization.CheckCallerMayCreateAsync</c> admits the secured columns only this
/// server writes, the stage, the filing date and the national-phase entry date of a new IP right included, because the create pipeline's own rules decide on
/// their values. So only
/// <c>RecordCreationService</c>, which runs those rules on every create, may ask it. An IL scan of <c>Sprk.Bff.Api</c> pins every reference (a call, a
/// method group, a lambda) to that type; a caller anywhere else fails.
/// </summary>
/// <remarks>Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire and must-not-fire controls. Not covered: reflection and
/// <c>dynamic</c> (code review). Whether the pipeline runs the right's rules is the rule list's test (<c>IpWritePathFoundationTests</c>).</remarks>
public class CreateCheckCallSiteGuardTests
{
    private const string Checks = "Sprk.Bff.Api.Services.Dataverse.CallerWriteAuthorization";
    private const string CreateCheck = "CheckCallerMayCreateAsync";
    private const string ColumnCheck = "NoFieldSecuredColumnAsync";
    private const string Pipeline = "Sprk.Bff.Api.Services.RecordCreation.RecordCreationService";

    /// <summary>Each reference to <paramref name="check"/> from an outer type that is not <paramref name="allowed"/>.</summary>
    private static List<string> OtherCallers(IEnumerable<Reference> references, string check, string allowed) =>
        references.Where(r => r.TargetType == Checks && r.TargetName == check && r.Outer != allowed)
            .Select(r => $"{r.Source} references {check} ({r.Opcode}); only {allowed} may").Distinct(StringComparer.Ordinal).ToList();

    private static List<Reference> Bff()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        return References(module);
    }

    [Fact(DisplayName = "Create check: only the record creation service asks whether a caller may create a row")]
    public void OnlyTheCreatePipelineAsksTheCreateCheck()
    {
        var references = Bff();

        Assert.Contains(references, r => r.Outer == Pipeline && r.TargetType == Checks && r.TargetName == CreateCheck);
        Assert.Contains(references, r => r.Outer == Checks && r.TargetType == Checks && r.TargetName == ColumnCheck);
        var problems = OtherCallers(references, CreateCheck, Pipeline).Concat(OtherCallers(references, ColumnCheck, Checks)).ToList();
        Assert.True(problems.Count == 0,
            "The create check admits secured columns whose values the create pipeline's rules decide, so a create elsewhere must go through the pipeline:\n  "
            + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "Create check guard controls: a call, a method group and a lambda in another type fire; the caller's AppendTo question does not")]
    public void Controls()
    {
        using var module = ModuleDefinition.ReadModule(typeof(CreateCheckCallerFixtures).Assembly.Location);
        var problems = OtherCallers(References(module), CreateCheck, Pipeline);

        foreach (var fixture in new[] { nameof(CreateCheckCallerFixtures.Direct), nameof(CreateCheckCallerFixtures.MethodGroup), nameof(CreateCheckCallerFixtures.InALambda) })
            Assert.Contains(problems, p => p.Contains($"{nameof(CreateCheckCallerFixtures)}::{fixture}(", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains(nameof(CreateCheckCallerFixtures.AnotherCheck), StringComparison.Ordinal));
    }
}

/// <summary>CONTROLS for <see cref="CreateCheckCallSiteGuardTests"/>: never called; the rule scans the BFF, so they are not themselves violations.</summary>
internal static class CreateCheckCallerFixtures
{
    internal static Task Direct(IDataverseUserClient user, DataverseWriteItemMapper.MappedItem item, CancellationToken ct) =>
        CallerWriteAuthorization.CheckCallerMayCreateAsync(user, Guid.Empty, "sprk_x", item, null, ct);

    internal static Delegate MethodGroup() => CallerWriteAuthorization.CheckCallerMayCreateAsync;

    internal static Func<Task> InALambda(IDataverseUserClient user, DataverseWriteItemMapper.MappedItem item) =>
        () => CallerWriteAuthorization.CheckCallerMayCreateAsync(user, Guid.Empty, "sprk_x", item, null, CancellationToken.None);

    internal static Task AnotherCheck(IDataverseUserClient user, CancellationToken ct) =>
        CallerWriteAuthorization.CheckCallerMayAppendToAsync(user, Guid.Empty, [], ct);
}
