using System.Reflection;
using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 063 (slice 063a; uac-r2 conditions 1 and a/e/f, 2026-12-17): the rules engine's renewal period output reaches the IP
/// module through ONE pinned seam. Two pins, IL scan of <c>Sprk.Bff.Api</c> (task 062's scan reused, as <see cref="IpCreatingActionWriterGuardTests"/>):
/// <list type="number">
/// <item><b>The writer.</b> <c>IpRenewalPeriodWriter.WriteAsync</c> is app-only and takes no principal, so a write is exactly as trusted as its
/// caller. <see cref="AllowedWriterCallers"/> is EMPTY.</item>
/// <item><b>The payload.</b> <c>IpRenewalPeriod</c> has one private constructor and one factory, <c>FromIntent</c>, which builds it only from the
/// engine's <c>RaiseRenewalIntent</c> and its run (ruling 2b). <see cref="AllowedFactoryCallers"/> is EMPTY.</item>
/// </list>
/// <para><b>Who may be added.</b> Rules task 405's executor method for <c>RaiseRenewalIntent</c> adds itself to both lists, under uac-r2 review,
/// with its own tests. <c>InteractiveRulesService.CommitAsync</c> (the in-request commit through <c>IPlanExecutor</c>) is NEVER listed (uac-r2
/// condition e): it is acceptable only while RightSource is unset (<c>RightSourceWiringGuardTests</c>), and if RightSource is ever wired, W3 and
/// 405 go back to uac-r2 first.</para>
/// <para><b>Receivers.</b> The writer implements no interface, is sealed, and nothing derives from it; the payload is a sealed class (no record copy
/// constructor) with exactly one constructor, private. Both pinned below, so a call cannot hide behind an interface or a subclass.</para>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI), with must-fire controls (a direct call, an awaited call, a method group, a
/// lambda) and must-not-fire controls (an allowed caller, a name only). Not covered: reflection and <c>dynamic</c> (code review).
/// </summary>
public class IpRenewalPeriodWriterCallerGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    internal const string Writer = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter";
    internal const string Period = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriod";

    internal static readonly MemberSig WriteAsync = Sig(Writer, "WriteAsync", Period, Ct);

    internal static readonly MemberSig FromIntent = Sig(Period, "FromIntent", "Spaarke.Rules.Plans.RaiseRenewalIntent", "System.Guid", "System.String", "System.Guid");

    /// <summary>
    /// The methods allowed to call <c>IpRenewalPeriodWriter.WriteAsync</c>: NONE yet. Rules task 405's executor method adds itself here under uac-r2
    /// review; <c>InteractiveRulesService.CommitAsync</c> never.
    /// </summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedWriterCallers = new HashSet<MemberSig>();

    /// <summary>
    /// The methods allowed to call <c>IpRenewalPeriod.FromIntent</c>: NONE yet. Rules task 405's executor method adds itself here under uac-r2
    /// review; <c>InteractiveRulesService.CommitAsync</c> never.
    /// </summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedFactoryCallers = new HashSet<MemberSig>();

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpRenewalGuardControlFixtures).Assembly.Location);

    private const string Fixtures = "Spaarke.ArchTests.IpRenewalGuardControlFixtures";

    // =====================================================================================
    // The real assembly (must not fire)
    // =====================================================================================

    [Fact(DisplayName = "IP renewal W3: no BFF method calls IpRenewalPeriodWriter.WriteAsync outside the (empty) allow-list")]
    public void TheWriterIsCalledOnlyByTheAllowList()
    {
        using var module = Bff();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), WriteAsync, AllowedWriterCallers, callers: module);
        problems.AddRange(DeclarationProblems(module, WriteAsync, "pinned target"));

        Assert.True(problems.Count == 0, "uac-r2 condition 1/a: the W3 writer is app-only and takes no principal; a caller is added only under uac-r2 "
                                         + "review (rules task 405's executor; never InteractiveRulesService.CommitAsync):\n  " + string.Join("\n  ", problems));
        Assert.Empty(AllowedWriterCallers);
    }

    [Fact(DisplayName = "IP renewal W3: no BFF method calls IpRenewalPeriod.FromIntent outside the (empty) allow-list")]
    public void TheFactoryIsCalledOnlyByTheAllowList()
    {
        using var module = Bff();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), FromIntent, AllowedFactoryCallers, callers: module);
        problems.AddRange(DeclarationProblems(module, FromIntent, "pinned target"));

        Assert.True(problems.Count == 0, "uac-r2 condition 1 (ruling 2b): the W3 payload is built only from the engine's intent, by the engine's "
                                         + "executor; a caller is added only under uac-r2 review:\n  " + string.Join("\n  ", problems));
        Assert.Empty(AllowedFactoryCallers);
    }

    [Fact(DisplayName = "IP renewal W3: the payload has one private constructor and one factory; the writer is sealed, has no interface and no subclass")]
    public void ThePayloadAndTheWriterCannotBeReachedAnotherWay()
    {
        var period = typeof(IpRenewalPeriod);
        var constructors = period.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.Single(constructors);
        Assert.True(constructors[0].IsPrivate, "IpRenewalPeriod's one constructor must be private");
        Assert.Empty(constructors[0].GetParameters());
        Assert.True(period.IsSealed);
        Assert.Null(period.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        var factories = period.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(m => m.ReturnType == period).Select(m => m.Name).ToList();
        Assert.Equal(["FromIntent"], factories);

        var writer = typeof(IpRenewalPeriodWriter);
        Assert.True(writer.IsSealed);
        Assert.Empty(writer.GetInterfaces());
        Assert.DoesNotContain(typeof(Program).Assembly.GetTypes(), t => t != writer && writer.IsAssignableFrom(t));
    }

    // =====================================================================================
    // Controls
    // =====================================================================================

    [Theory(DisplayName = "IP renewal W3 guard control (must fire): a writer call outside the allow-list, as a call, an await, a method group, a lambda")]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignWrite))]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignAwaitedWrite))]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignWriteMethodGroup))]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignWriteLambda))]
    public void FiresOnAWriterCallOutsideTheAllowList(string fixture)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteAsync, AllowedWriterCallers),
            p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "IP renewal W3 guard control (must fire): a factory call outside the allow-list, as a call and a lambda")]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignBuild))]
    [InlineData(nameof(IpRenewalGuardControlFixtures.ForeignBuildLambda))]
    public void FiresOnAFactoryCallOutsideTheAllowList(string fixture)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, FromIntent, AllowedFactoryCallers),
            p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP renewal W3 guard control (must not fire): an allowed caller passes; a method that only names the targets does not fire")]
    public void AnAllowedCallerPasses_AndANameOnlyDoesNotFire()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowedWriter = new HashSet<MemberSig> { Sig(Fixtures, nameof(IpRenewalGuardControlFixtures.ForeignWrite), Writer, Period) };
        var allowedFactory = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpRenewalGuardControlFixtures.ForeignBuild), "Spaarke.Rules.Plans.RaiseRenewalIntent"),
        };

        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteAsync, allowedWriter, callers: module),
            p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.ForeignWrite)}(", StringComparison.Ordinal));
        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, FromIntent, allowedFactory, callers: module),
            p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.ForeignBuild)}(", StringComparison.Ordinal));
        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteAsync, AllowedWriterCallers),
            p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.NameOnly)}(", StringComparison.Ordinal));
        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, FromIntent, AllowedFactoryCallers),
            p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalGuardControlFixtures.NameOnly)}(", StringComparison.Ordinal));
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpRenewalPeriodWriterCallerGuardTests"/>: never called. They live in the test assembly, so they are not
/// violations (the rules scan <c>Sprk.Bff.Api</c>).</summary>
internal static class IpRenewalGuardControlFixtures
{
    internal static Task<IpRenewalWriteResult> ForeignWrite(IpRenewalPeriodWriter writer, IpRenewalPeriod period) =>
        writer.WriteAsync(period, CancellationToken.None);

    internal static async Task<bool> ForeignAwaitedWrite(IpRenewalPeriodWriter writer, IpRenewalPeriod period, CancellationToken ct)
    {
        var result = await writer.WriteAsync(period, ct).ConfigureAwait(false);
        return result.Outcome == IpRenewalWriteOutcome.Written;
    }

    internal static Func<IpRenewalPeriod, CancellationToken, Task<IpRenewalWriteResult>> ForeignWriteMethodGroup(IpRenewalPeriodWriter writer) =>
        writer.WriteAsync;

    internal static Func<Task<IpRenewalWriteResult>> ForeignWriteLambda(IpRenewalPeriodWriter writer, IpRenewalPeriod period) =>
        () => writer.WriteAsync(period, CancellationToken.None);

    internal static IpRenewalPeriod ForeignBuild(Spaarke.Rules.Plans.RaiseRenewalIntent intent) =>
        IpRenewalPeriod.FromIntent(intent, Guid.NewGuid(), "release", Guid.NewGuid());

    internal static Func<IpRenewalPeriod> ForeignBuildLambda(Spaarke.Rules.Plans.RaiseRenewalIntent intent, Guid right) =>
        () => IpRenewalPeriod.FromIntent(intent, right, "release", right);

    internal static string NameOnly() => nameof(IpRenewalPeriodWriter.WriteAsync) + nameof(IpRenewalPeriod.FromIntent);
}
