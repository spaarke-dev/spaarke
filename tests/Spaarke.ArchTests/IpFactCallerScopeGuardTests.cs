using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Mono.Cecil;
using NodaTime;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;
using static Spaarke.ArchTests.IpFamilyWizardDecisionCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 061, fix round 1 (uac-r2 ruling 2b): the caller-scoped fact read is never a source for an engine write; the rules
/// engine reads facts only through the background path. Three rules, scanned over the IL of <c>Sprk.Bff.Api</c> (the scan of
/// <see cref="IpCloseWriterCallSiteGuardTests"/> reused):
/// <list type="number">
/// <item>the route's caller-scoped read (<c>IpFactSource.ReadAfterAccessCheckAsync</c>) is referenced only by the route handler
/// (<c>IpFactEndpoints.GetFactsAsync</c>);</item>
/// <item>the user batch (<c>IpFactSource.ReadManyAsync</c>) has NO caller in <c>src</c> yet, and the user caller (<c>FactCaller.ForUser</c>) has
/// exactly four, each listed in <see cref="Pins"/> with its reason: the rules timeline (<c>TimelineService</c>, both call sites: display only,
/// feeds no write), the intake gate's <c>FactResolverCandidateAccess.CanCallerReadAsync</c> (a fail-closed boolean, narrow-only) and
/// <c>InteractiveRulesService.EvaluateAsync</c> (preview only while <c>RightSource</c> is unset, <c>RightSourceWiringGuardTests</c>; commit must
/// re-evaluate with background facts before <c>RightSource</c> is wired, uac-r2 precondition 2026-12-13). The docket build and the impact
/// preview add themselves here, with uac-r2's sign-off and the reason in a comment, and never as the source of a write;</item>
/// <item>no method of <c>Sprk.Bff.Api.Services.Rules</c> (the engine) references the concrete <c>IpFactSource</c>: the engine goes through its port.</item>
/// </list>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI). Not covered: reflection and <c>dynamic</c> (code review), and the
/// <em>value</em> flowing through <c>FactContext.Caller</c> (which <c>ForUser</c>'s pin makes a background caller by construction).
/// </summary>
public class IpFactCallerScopeGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    private const string Guid = "System.Guid";
    private const string Instant = "NodaTime.Instant";
    private const string FactSource = "Sprk.Bff.Api.Services.Ip.IpFactSource";
    private const string Endpoints = "Sprk.Bff.Api.Api.Ip.IpFactEndpoints";
    private const string Caller = "Sprk.Bff.Api.Services.Rules.Facts.FactCaller";
    private const string EngineNamespace = "Sprk.Bff.Api.Services.Rules.";

    internal static readonly MemberSig ReadAfterAccessCheckAsync = Sig(FactSource, "ReadAfterAccessCheckAsync", Guid, Instant, "Microsoft.AspNetCore.Http.HttpContext", Ct);
    internal static readonly MemberSig ReadManyAsync = Sig(FactSource, "ReadManyAsync", "System.Collections.Generic.IReadOnlyCollection`1<System.Guid>", Instant, Caller, Ct);
    internal static readonly MemberSig ForUser = Sig(Caller, "ForUser", "System.Security.Claims.ClaimsPrincipal");
    internal static readonly MemberSig GetFactsAsync = Sig(Endpoints, "GetFactsAsync", Guid, "Microsoft.AspNetCore.Http.HttpContext", FactSource, Ct);

    private const string User = "System.Security.Claims.ClaimsPrincipal";
    private const string NullableGuid = "System.Nullable`1<System.Guid>";

    // The four reviewed FactCaller.ForUser callers (uac-r2 pass 2, 2026-12-17). Each reads as the caller, so none may feed a write.

    /// <summary>The family timeline's member listing: display only; feeds no write.</summary>
    internal static readonly MemberSig TimelineGetFamilyAsync =
        Sig("Sprk.Bff.Api.Services.Rules.Timeline.TimelineService", "GetFamilyAsync", Guid, "System.Boolean", User, Ct);

    /// <summary>The family timeline's per-right fact read: display only; feeds no write.</summary>
    internal static readonly MemberSig TimelineResolveAsync =
        Sig("Sprk.Bff.Api.Services.Rules.Timeline.TimelineService", "ResolveAsync",
            "System.Collections.Generic.IReadOnlyList`1<System.Guid>", NullableGuid, User, Instant, Ct);

    /// <summary>The intake gate's candidate-access check: reduces to a fail-closed boolean; narrow-only.</summary>
    internal static readonly MemberSig CanCallerReadAsync =
        Sig("Sprk.Bff.Api.Services.Rules.Intake.Gate.FactResolverCandidateAccess", "CanCallerReadAsync", Guid, User, Ct);

    /// <summary>The interactive evaluation: preview only while RightSource is unset (RightSourceWiringGuardTests); commit must re-evaluate
    /// with background facts before RightSource is wired (uac-r2 precondition, 2026-12-13).</summary>
    internal static readonly MemberSig InteractiveEvaluateAsync =
        Sig("Sprk.Bff.Api.Services.Rules.Interactive.InteractiveRulesService", "EvaluateAsync", Guid, NullableGuid, NullableGuid, "System.String", User, Ct);

    /// <summary>Each caller-scoped member and the methods allowed to reference it. Empty means nobody yet (add with uac-r2's sign-off).</summary>
    internal static readonly IReadOnlyList<(MemberSig Target, IReadOnlySet<MemberSig> Allowed)> Pins =
    [
        (ReadAfterAccessCheckAsync, new HashSet<MemberSig> { GetFactsAsync }),
        (ReadManyAsync, new HashSet<MemberSig>()),
        (ForUser, new HashSet<MemberSig>
        {
            TimelineGetFamilyAsync, // display only; feeds no write
            TimelineResolveAsync, // display only; feeds no write
            CanCallerReadAsync, // reduces to a fail-closed boolean; narrow-only
            // preview only while RightSource is unset (RightSourceWiringGuardTests); commit must re-evaluate with background facts before
            // RightSource is wired (2026-12-13 precondition)
            InteractiveEvaluateAsync,
        }),
    ];

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpFactCallerScopeGuardControlFixtures).Assembly.Location);

    /// <summary>Rule 3: every reference to a member of the concrete fact source from a method whose declaring type starts with <paramref name="enginePrefix"/>.</summary>
    internal static List<string> EngineReachProblems(IReadOnlyList<Reference> references, string enginePrefix) =>
        references
            .Where(r => r.TargetType == FactSource && r.Source.StartsWith(enginePrefix, StringComparison.Ordinal))
            .Select(r => $"{r.Source} references {r.Target} ({r.Opcode}): the engine reads facts through IIpFactSource, never the concrete caller-scoped source")
            .Distinct(StringComparer.Ordinal)
            .ToList();

    // =====================================================================================
    // The real assembly (must not fire)
    // =====================================================================================

    [Fact(DisplayName = "IP fact read: the caller-scoped reads are referenced only where pinned (the route handler; nobody else yet)")]
    public void TheCallerScopedReadsHaveOnlyTheirPinnedCallers()
    {
        using var module = Bff();
        var references = References(module);

        var problems = new List<string>();
        foreach (var (target, allowed) in Pins)
        {
            problems.AddRange(DeclarationProblems(module, target, "pinned target"));
            problems.AddRange(CallerProblems(references, target, allowed, callers: module));
        }

        Assert.True(problems.Count == 0,
            "uac-r2 ruling 2b: the caller-scoped fact read is never a source for an engine write; its callers are pinned "
            + "(a new caller needs uac-r2's sign-off and must not feed a write):\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP fact read: the rules engine never references the concrete fact source (it reads through its port)")]
    public void TheEngineReadsOnlyThroughItsPort()
    {
        using var module = Bff();
        var references = References(module);

        var problems = EngineReachProblems(references, EngineNamespace);

        Assert.True(problems.Count == 0, "uac-r2 ruling 2b: engine evaluation uses only the background path through IIpFactSource:\n  " + string.Join("\n  ", problems));
        // The scan sees the engine: its job handler builds the background caller, so a vanished reference means the rule scans nothing.
        Assert.Contains(references, r => r.Target.StartsWith(Caller + "::ForBackgroundRun(", StringComparison.Ordinal) && r.Source.StartsWith(EngineNamespace, StringComparison.Ordinal));
    }

    // =====================================================================================
    // Controls
    // =====================================================================================

    private const string Fixtures = "Spaarke.ArchTests.IpFactCallerScopeGuardControlFixtures";

    [Theory(DisplayName = "IP fact read guard control (must fire): a user batch, the route read from elsewhere and a user caller each fire from outside their pins")]
    [InlineData(nameof(IpFactCallerScopeGuardControlFixtures.UserBatch), "ReadManyAsync")]
    [InlineData(nameof(IpFactCallerScopeGuardControlFixtures.RouteReadElsewhere), "ReadAfterAccessCheckAsync")]
    [InlineData(nameof(IpFactCallerScopeGuardControlFixtures.BuildsAUserCaller), "ForUser")]
    [InlineData(nameof(IpFactCallerScopeGuardControlFixtures.UserBatchAsAMethodGroup), "ReadManyAsync")]
    public void FiresOnACallerScopedReadOutsideItsPin(string fixture, string target)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        var problems = Pins.SelectMany(p => CallerProblems(references, p.Target, p.Allowed)).ToList();

        Assert.Contains(problems, p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal) && p.Contains($"::{target}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP fact read guard control (must fire): an engine-side method that references the concrete fact source")]
    public void FiresOnAnEngineMethodThatReachesTheConcreteSource()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        var problems = EngineReachProblems(references, Fixtures);

        Assert.Contains(problems, p => p.StartsWith($"{Fixtures}::{nameof(IpFactCallerScopeGuardControlFixtures.EngineReadsTheConcreteSource)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP fact read guard control (must not fire): a read through the port as the background caller touches no pinned member and no concrete source")]
    public void AReadThroughThePortAsTheBackgroundCallerPasses()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        var scoped = Pins.SelectMany(p => CallerProblems(references, p.Target, p.Allowed)).ToList();
        var reach = EngineReachProblems(references, Fixtures);

        Assert.DoesNotContain(scoped, p => p.StartsWith($"{Fixtures}::{nameof(IpFactCallerScopeGuardControlFixtures.BackgroundReadThroughThePort)}(", StringComparison.Ordinal));
        Assert.DoesNotContain(reach, p => p.StartsWith($"{Fixtures}::{nameof(IpFactCallerScopeGuardControlFixtures.BackgroundReadThroughThePort)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP fact read guard control (must not fire): the pinned caller of the route read passes")]
    public void ThePinnedCallerPasses()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpFactCallerScopeGuardControlFixtures.RouteReadElsewhere), FactSource, "Microsoft.AspNetCore.Http.HttpContext"),
        };

        var problems = CallerProblems(references, ReadAfterAccessCheckAsync, allowed, callers: module);

        Assert.Empty(problems);
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpFactCallerScopeGuardTests"/>: never called. They live in the test assembly, so they are not
/// violations (the rules scan <c>Sprk.Bff.Api</c>).</summary>
internal static class IpFactCallerScopeGuardControlFixtures
{
    internal static Task<IReadOnlyList<IpFactBatchItem>> UserBatch(IpFactSource source) =>
        source.ReadManyAsync([System.Guid.Empty], default(Instant), FactCaller.ForBackgroundRun(), CancellationToken.None);

    internal static Func<IReadOnlyCollection<System.Guid>, Instant, FactCaller, CancellationToken, Task<IReadOnlyList<IpFactBatchItem>>> UserBatchAsAMethodGroup(IpFactSource source) =>
        source.ReadManyAsync;

    internal static Task<IpFactReadResult> RouteReadElsewhere(IpFactSource source, HttpContext context) =>
        source.ReadAfterAccessCheckAsync(System.Guid.Empty, default(Instant), context, CancellationToken.None);

    internal static FactCaller BuildsAUserCaller(ClaimsPrincipal user) => FactCaller.ForUser(user);

    internal static Task<IpFactReadResult> EngineReadsTheConcreteSource(IpFactSource source) =>
        source.ReadAsync(System.Guid.Empty, default(Instant), FactCaller.ForBackgroundRun(), CancellationToken.None);

    internal static Task<IpFactReadResult> BackgroundReadThroughThePort(IIpFactSource port) =>
        port.ReadAsync(System.Guid.Empty, default(Instant), FactCaller.ForBackgroundRun(), CancellationToken.None);
}
