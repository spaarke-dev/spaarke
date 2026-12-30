using System.Reflection;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 038 (uac-r2 ruling 2026-12-11; design notes/task-038-design.md §4): the IP owner rule has ONE way in.
/// Pinned here by compiled call site (IL, so a call in a lambda or a state machine counts and a <c>nameof</c> does not):
/// <list type="bullet">
/// <item>the resolver's <c>IpOwnerAnswerAsync</c> and <c>ResolveDefaultOwnerTeamAsync</c> (the default team) are called only from
/// <c>OrdinaryAnswerAsync</c>, which the parents path and the user path call after the secure-if-any decision — so no path reaches
/// a default team for an IP table, and no path reaches the IP team without the table-set rule;</item>
/// <item><see cref="IpRecordOwnerTeam.IdentifyAsync"/> and <see cref="IpRecordOwnerTeam.MembersTeamAsync"/> are called only from the
/// resolver's <c>IpOwnerTeamForAsync</c>;</item>
/// <item>(uac-r2 pass 1, by exact overload) the internal name-parameterised <c>RestrictedContentOwnerTeam.IdentifyAsync(dataverse,
/// teamName, …)</c> is called only from the public restricted-content overload and <see cref="IpRecordOwnerTeam.IdentifyAsync"/>,
/// and the default-team reads (<c>ReadDefaultOwnerTeamAsync</c>, <c>RecordOwnerLookupCache.DefaultOwnerTeamAsync</c>) only from
/// <c>ResolveDefaultOwnerTeamAsync</c>;</item>
/// <item>no IP writer (a type in <c>Sprk.Bff.Api.Services.Ip</c>: the census entries' IP writers, design K1) builds its owner
/// question with <see cref="RecordOwnershipContext.ContentOf"/>, <see cref="RecordOwnershipContext.ForParents"/>, a
/// <see cref="RecordOwnershipContext.WhenUnfiled"/> option or <see cref="RecordOwnershipContext.KeepCreatorUnlessTargetIsTeamOwned"/>.</item>
/// </list>
/// Enforced by: this guard (Stop hook and CI), with must-fire and must-not-fire controls.
/// <para><b>Maintenance.</b> A new caller of a pinned method is a design change for uac-r2: add it to <see cref="AllowList"/> only
/// with their agreement. A stale entry (the call is gone) fails too, so the list follows the code. A new IP writer outside
/// <c>Services/Ip</c> joins <see cref="IpOwnerRuleCensusTests"/> and, if it builds its own question, <see cref="IpWriterNamespaces"/>.</para>
/// </summary>
public class IpOwnerRuleCallerGuardTests
{
    private const string OrdinaryAnswer = "OrdinaryAnswerAsync";
    private const string IpAnswer = "IpOwnerAnswerAsync";
    private const string IpTeamFor = "IpOwnerTeamForAsync";
    private const string DefaultTeam = "ResolveDefaultOwnerTeamAsync";

    private static readonly IReadOnlyList<(Type Target, string TargetMethod, Type Caller, string CallerMethod)> AllowList = new[]
    {
        (typeof(RecordOwnershipResolver), OrdinaryAnswer, typeof(RecordOwnershipResolver), "ResolveFromParentsAsync"),
        (typeof(RecordOwnershipResolver), OrdinaryAnswer, typeof(RecordOwnershipResolver), "ResolveFromUserAsync"),
        (typeof(RecordOwnershipResolver), IpAnswer, typeof(RecordOwnershipResolver), OrdinaryAnswer),
        (typeof(RecordOwnershipResolver), DefaultTeam, typeof(RecordOwnershipResolver), OrdinaryAnswer),
        (typeof(RecordOwnershipResolver), IpTeamFor, typeof(RecordOwnershipResolver), IpAnswer),
        (typeof(IpRecordOwnerTeam), nameof(IpRecordOwnerTeam.IdentifyAsync), typeof(RecordOwnershipResolver), IpTeamFor),
        (typeof(IpRecordOwnerTeam), nameof(IpRecordOwnerTeam.MembersTeamAsync), typeof(RecordOwnershipResolver), IpTeamFor),
    };

    private static readonly (Type Type, string Method)[] Targets = AllowList.Select(a => (a.Target, a.TargetMethod)).Distinct().ToArray();

    /// <summary>The namespaces whose types are IP writers for the question-builder ban.</summary>
    internal static readonly string[] IpWriterNamespaces = ["Sprk.Bff.Api.Services.Ip"];

    /// <summary>The question builders and options an IP writer never uses (the setters are the init accessors).</summary>
    private static readonly (Type Type, string Method)[] BannedForIpWriters =
    [
        (typeof(RecordOwnershipContext), nameof(RecordOwnershipContext.ContentOf)),
        (typeof(RecordOwnershipContext), nameof(RecordOwnershipContext.ForParents)),
        (typeof(RecordOwnershipContext), "set_" + nameof(RecordOwnershipContext.WhenUnfiled)),
        (typeof(RecordOwnershipContext), "set_" + nameof(RecordOwnershipContext.KeepCreatorUnlessTargetIsTeamOwned)),
    ];

    [Fact(DisplayName = "Task 038: the IP owner rule and the default team are reached only through OrdinaryAnswerAsync")]
    public void TheIpRuleAndTheDefaultTeam_HaveOneWayIn()
    {
        var calls = CallsOf(typeof(Program).Assembly.GetTypes(), Targets);

        var outside = calls
            .Where(c => !AllowList.Any(a => a.Target == c.Target && a.TargetMethod == c.TargetMethod && a.Caller == c.Caller && a.CallerMethod == c.CallerMethod))
            .Select(c => $"{c.Caller.FullName}.{c.CallerMethod} -> {c.Target.Name}.{c.TargetMethod}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(outside.Length == 0,
            "The IP owner rule (task 038) and a business unit's default team are reached only through the resolver's one ordinary "
            + "answer, so an IP table never gets a default team. Not on the list:\n" + string.Join("\n", outside));

        var stale = AllowList
            .Where(a => !calls.Any(c => c.Target == a.Target && c.TargetMethod == a.TargetMethod && c.Caller == a.Caller && c.CallerMethod == a.CallerMethod))
            .Select(a => $"{a.Caller.Name}.{a.CallerMethod} -> {a.TargetMethod}")
            .ToArray();
        Assert.True(stale.Length == 0, "An allow-list entry is no longer a call (the scan lost its signal, or remove it): " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "Task 038: no IP writer builds its owner question with ContentOf, ForParents, WhenUnfiled or KeepCreator")]
    public void NoIpWriter_UsesABannedQuestionShape()
    {
        var ipTypes = typeof(Program).Assembly.GetTypes()
            .Where(t => t.Namespace is { } ns && IpWriterNamespaces.Any(n => ns == n || ns.StartsWith(n + ".", StringComparison.Ordinal)))
            .ToArray();
        Assert.NotEmpty(ipTypes); // non-vacuity: the IP namespace is scanned

        var found = CallsOf(ipTypes, BannedForIpWriters)
            .Select(c => $"{c.Caller.FullName}.{c.CallerMethod} -> {c.Target.Name}.{c.TargetMethod}")
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.True(found.Length == 0,
            "An IP writer asks the resolver with a question that can skip the IP rule (content-of, parents-only, an unfiled or "
            + "keep-creator option): ask ForRow / ForChild / ReparentAsync with the table named.\n" + string.Join("\n", found));
    }

    [Fact(DisplayName = "Task 038 control: a direct or lambda call of a pinned method is found; a nameof is not")]
    public void Detector_MustFireAndMustNotFire()
    {
        var fixtures = new[] { typeof(IpOwnerControlDirectCaller), typeof(IpOwnerControlLambdaCaller), typeof(IpOwnerControlNameOnly) };
        var found = CallsOf(fixtures.SelectMany(IlCallScan.WithNested), Targets)
            .Select(c => c.Caller.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { nameof(IpOwnerControlDirectCaller), nameof(IpOwnerControlLambdaCaller) }, found);

        var banned = CallsOf(
                new[] { typeof(IpOwnerControlContentOfCaller), typeof(IpOwnerControlKeepCreatorCaller), typeof(IpOwnerControlForRowCaller) }
                    .SelectMany(IlCallScan.WithNested), BannedForIpWriters)
            .Select(c => c.Caller.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { nameof(IpOwnerControlContentOfCaller), nameof(IpOwnerControlKeepCreatorCaller) }, banned);
    }

    // ── uac-r2 pass 1: exact-overload pins (an overload shares its name, so these match by metadata identity) ─────────

    /// <summary>The internal name-parameterised identify (<c>IdentifyAsync(dataverse, teamName, unit, secure, ct)</c>): it takes
    /// ANY team name, so only the restricted-content public overload (its own configured name) and
    /// <see cref="IpRecordOwnerTeam.IdentifyAsync"/> (the IP owner team's configured name) call it.</summary>
    internal static readonly MethodInfo NamedIdentify = typeof(RestrictedContentOwnerTeam).GetMethod(
        nameof(RestrictedContentOwnerTeam.IdentifyAsync), BindingFlags.NonPublic | BindingFlags.Static,
        [typeof(Spaarke.Dataverse.IGenericEntityService), typeof(string), typeof(Guid), typeof(Guid?), typeof(CancellationToken)])
        ?? throw new InvalidOperationException("RestrictedContentOwnerTeam's name-parameterised IdentifyAsync is gone: update this pin.");

    private static readonly MethodInfo PublicIdentify = typeof(RestrictedContentOwnerTeam).GetMethod(
        nameof(RestrictedContentOwnerTeam.IdentifyAsync), BindingFlags.Public | BindingFlags.Static,
        [typeof(Spaarke.Dataverse.IGenericEntityService), typeof(Microsoft.Extensions.Configuration.IConfiguration), typeof(Guid), typeof(Guid?), typeof(CancellationToken)])
        ?? throw new InvalidOperationException("RestrictedContentOwnerTeam's public IdentifyAsync is gone: update this pin.");

    private static readonly MethodInfo IpIdentify = typeof(IpRecordOwnerTeam).GetMethod(
        nameof(IpRecordOwnerTeam.IdentifyAsync), BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException("IpRecordOwnerTeam.IdentifyAsync is gone: update this pin.");

    /// <summary>The default-team reads: the resolver's Dataverse read and the lookup cache's per-unit memo.</summary>
    internal static readonly MethodInfo ReadDefaultTeam = typeof(RecordOwnershipResolver).GetMethod(
        "ReadDefaultOwnerTeamAsync", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("RecordOwnershipResolver.ReadDefaultOwnerTeamAsync is gone: update this pin.");

    internal static readonly MethodInfo CachedDefaultTeam = typeof(RecordOwnerLookupCache).GetMethod(
        "DefaultOwnerTeamAsync", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("RecordOwnerLookupCache.DefaultOwnerTeamAsync is gone: update this pin.");

    private static readonly MethodInfo ResolveDefaultTeam = typeof(RecordOwnershipResolver).GetMethod(
        DefaultTeam, BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("RecordOwnershipResolver.ResolveDefaultOwnerTeamAsync is gone: update this pin.");

    /// <summary>(target, the one allowed source method). The default-team reads are reached only from
    /// <c>ResolveDefaultOwnerTeamAsync</c>, which <see cref="AllowList"/> pins to <c>OrdinaryAnswerAsync</c>; a call from a lambda
    /// inside the allowed method (the cache's read delegate) counts as that method.</summary>
    internal static readonly IReadOnlyList<(MethodInfo Target, MethodInfo Caller)> ExactAllowList =
    [
        (NamedIdentify, PublicIdentify),
        (NamedIdentify, IpIdentify),
        (ReadDefaultTeam, ResolveDefaultTeam),
        (CachedDefaultTeam, ResolveDefaultTeam),
    ];

    [Fact(DisplayName = "Task 038 (uac-r2 pass 1): the named identify and the default-team reads have one way in each, by exact overload")]
    public void TheNamedIdentifyAndTheDefaultTeamReads_HaveOneWayIn()
    {
        var problems = ExactCallProblems(IlCallScan.MethodReferences(typeof(Program).Assembly.GetTypes()), ExactAllowList);
        Assert.True(problems.Count == 0,
            "The name-parameterised RestrictedContentOwnerTeam.IdentifyAsync takes any team name, and the default-team reads answer "
            + "a default team: each is reached only from its pinned caller (uac-r2 pass 1).\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 038 control (uac-r2 pass 1): a call of the named identify or a default-team read from elsewhere is found; the allowed callers and the public overload are not")]
    public void ExactPins_MustFireAndMustNotFire()
    {
        var fixtures = new[] { typeof(IpOwnerControlNamedIdentifyCaller), typeof(IpOwnerControlPublicIdentifyCaller), typeof(IpOwnerControlDefaultTeamCaller) }
            .SelectMany(IlCallScan.WithNested);
        var found = ExactCallProblems(IlCallScan.MethodReferences(fixtures), ExactAllowList);

        Assert.Contains(found, p => p.Contains(nameof(IpOwnerControlNamedIdentifyCaller), StringComparison.Ordinal)); // must fire
        Assert.Contains(found, p => p.Contains(nameof(IpOwnerControlDefaultTeamCaller), StringComparison.Ordinal));   // must fire (lambda)
        Assert.DoesNotContain(found, p => p.Contains(nameof(IpOwnerControlPublicIdentifyCaller), StringComparison.Ordinal)); // must not fire

        // Must not fire: the live allowed callers (scanned alone) give no outside call; they are not stale either.
        var allowedTypes = new[] { typeof(RestrictedContentOwnerTeam), typeof(IpRecordOwnerTeam), typeof(RecordOwnershipResolver) }
            .SelectMany(IlCallScan.WithNested);
        Assert.Empty(ExactCallProblems(IlCallScan.MethodReferences(allowedTypes), ExactAllowList));
    }

    /// <summary>Every call of an <paramref name="allow"/> target from a source method not paired with it, and every pair that
    /// is no longer a call (stale) when the scan saw the pair's caller type.</summary>
    internal static IReadOnlyList<string> ExactCallProblems(
        IEnumerable<(Type Caller, MethodBase CallerMethod, MethodBase Target)> references,
        IReadOnlyList<(MethodInfo Target, MethodInfo Caller)> allow)
    {
        var targets = allow.Select(a => a.Target).Distinct().ToArray();
        var calls = references
            .Select(r => (r.Caller, r.CallerMethod, Target: targets.FirstOrDefault(t => r.Target.HasSameMetadataDefinitionAs(t))))
            .Where(r => r.Target is not null)
            .ToArray();

        bool IsAllowed(Type caller, MethodBase callerMethod, MethodInfo target, MethodInfo allowedCaller)
        {
            if (IlCallScan.Outermost(caller) != allowedCaller.DeclaringType)
                return false;
            if (IlCallScan.SourceMethod(caller, callerMethod) is { } source)
                return source.HasSameMetadataDefinitionAs(allowedCaller);
            // A lambda's body: the compiler names it <{method}>b__N, so it counts only inside the allowed method itself.
            return callerMethod.Name.StartsWith("<" + allowedCaller.Name + ">b__", StringComparison.Ordinal);
        }

        var problems = calls
            .Where(c => !allow.Any(a => a.Target == c.Target && IsAllowed(c.Caller, c.CallerMethod, c.Target!, a.Caller)))
            .Select(c => $"{IlCallScan.Outermost(c.Caller).FullName}.{IlCallScan.SourceMethodName(c.Caller, c.CallerMethod)} -> "
                + $"{c.Target!.DeclaringType!.Name}.{c.Target.Name}({string.Join(", ", c.Target.GetParameters().Select(p => p.ParameterType.Name))})")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        var scannedTypes = references.Select(r => IlCallScan.Outermost(r.Caller)).ToHashSet();
        problems.AddRange(allow
            .Where(a => scannedTypes.Contains(a.Caller.DeclaringType!)
                && !calls.Any(c => c.Target == a.Target && IsAllowed(c.Caller, c.CallerMethod, c.Target!, a.Caller)))
            .Select(a => $"stale: {a.Caller.DeclaringType!.Name}.{a.Caller.Name} no longer calls {a.Target.DeclaringType!.Name}.{a.Target.Name}"));
        return problems;
    }

    private static IReadOnlyList<(Type Target, string TargetMethod, Type Caller, string CallerMethod)> CallsOf(
        IEnumerable<Type> types, IReadOnlyCollection<(Type Type, string Method)> targets) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType is { } declaring && targets.Contains((declaring, r.Target.Name)))
            .Select(r => (r.Target.DeclaringType!, r.Target.Name, IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)))
            .ToArray();
}

internal static class IpOwnerControlDirectCaller
{
    public static Task<IpMembersTeamStatus> Ask() => IpRecordOwnerTeam.MembersTeamAsync(null!, "x", Guid.Empty, CancellationToken.None);
}

internal static class IpOwnerControlLambdaCaller
{
    public static Func<Task<RestrictedContentOwnerTeamIdentity>> Ask() =>
        () => IpRecordOwnerTeam.IdentifyAsync(null!, null!, Guid.Empty, null, CancellationToken.None);
}

/// <summary>MUST FIRE (uac-r2 pass 1): a direct call of the internal name-parameterised identify from outside its two callers.</summary>
internal static class IpOwnerControlNamedIdentifyCaller
{
    public static Task<RestrictedContentOwnerTeamIdentity> Ask() =>
        RestrictedContentOwnerTeam.IdentifyAsync(null!, "Any Team", Guid.Empty, null, CancellationToken.None);
}

/// <summary>MUST NOT FIRE (uac-r2 pass 1): the public overload (its own configured name) is not the pinned overload.</summary>
internal static class IpOwnerControlPublicIdentifyCaller
{
    public static Task<RestrictedContentOwnerTeamIdentity> Ask() =>
        RestrictedContentOwnerTeam.IdentifyAsync(null!, (Microsoft.Extensions.Configuration.IConfiguration)null!, Guid.Empty, null, CancellationToken.None);
}

/// <summary>MUST FIRE (uac-r2 pass 1): the lookup cache's default-team memo reached from a lambda outside the resolver.</summary>
internal static class IpOwnerControlDefaultTeamCaller
{
    public static Func<RecordOwnerLookupCache, Task<RecordOwnerResolution>> Ask() =>
        cache => cache.DefaultOwnerTeamAsync(Guid.Empty, null!);
}

internal static class IpOwnerControlNameOnly
{
    public static string Ask() => nameof(IpRecordOwnerTeam.IdentifyAsync) + nameof(IpRecordOwnerTeam.MembersTeamAsync);
}

internal static class IpOwnerControlContentOfCaller
{
    public static RecordOwnershipContext Ask() => RecordOwnershipContext.ContentOf("sprk_ipright", Guid.Empty);
}

internal static class IpOwnerControlKeepCreatorCaller
{
    public static RecordOwnershipContext Ask() =>
        RecordOwnershipContext.ForRow("sprk_ipright", Array.Empty<KeyValuePair<string, RecordOwnershipParent?>>()) with
        {
            KeepCreatorUnlessTargetIsTeamOwned = true,
        };
}

internal static class IpOwnerControlForRowCaller
{
    public static RecordOwnershipContext Ask() =>
        RecordOwnershipContext.ForRow("sprk_ipright", Array.Empty<KeyValuePair<string, RecordOwnershipParent?>>());
}

/// <summary>
/// spaarke-ip-module-r1 task 038 (design §4 census entry): every server create of an IP owner table that the census scanner can
/// see (<see cref="RecordOwnerAssignmentCensusTests.ScanSites"/>: a literal or <c>const</c> table) is listed here with its writer
/// and its question builder, and every listed writer routes through the resolver. The unscanned IP writers (a table held in a
/// variable, a re-file) are listed too and must call the resolver. An unlisted create of an IP table fails the build.
/// Enforced by: this guard (Stop hook and CI), with a must-fire control (a seeded unlisted create is found) and a must-not-fire
/// control (a seeded create of a non-IP table is not).
/// <para><b>Maintenance.</b> A new IP create path: add it to <see cref="Census"/> (scanned) or <see cref="UnscannedIpWriters"/>
/// (variable table, re-file) with its question builder. It must ask the resolver with the table named (ForRow / ForChild /
/// ForExistingRowAsync / ReparentAsync), never ContentOf, ForParents or a keep-creator option (<see cref="IpOwnerRuleCallerGuardTests"/>).
/// The family root's un-wall (task 031) joins <see cref="UnscannedIpWriters"/> when it lands (<see cref="UnwallRootTypeGuardTests"/>).</para>
/// </summary>
public class IpOwnerRuleCensusTests
{
    /// <summary>A scanned create of an IP owner table. <paramref name="QuestionBuilder"/> is the exact question text the writer
    /// asks the resolver with, and <paramref name="OwnedOnly"/> the exact text of its refusal of any non-Owned answer: both must
    /// stay in the file, so the row's owner is the resolver's named team or nothing is written.</summary>
    internal sealed record IpCreate(string FileName, string Table, int Count, string Writer, string QuestionBuilder, string OwnedOnly);

    internal sealed record IpWriter(string FileName, string Writer, string QuestionBuilder, string ResolverCall);

    /// <summary>The scanned creates of IP owner tables (literal or const table).</summary>
    internal static readonly IReadOnlyList<IpCreate> Census =
    [
        // Task 037b (merged into 038): the wizard run row. Its owner comes from RecordOwnershipResolver over ForChild(row) (the
        // family stamp files it; the basis right is a citation), so the non-secure answer is the IP owner team of the family's
        // unit (option C) and a walled family's run goes to Secure Record Owners (design §1). The writer refuses any answer that is
        // not Owned (Q3): nothing is written, so the row is never left owned by the application user.
        new("IpWizardRunWriter.cs", "sprk_ipwizardrun", 1, "IpWizardRunWriter.StartRowAsync",
            "RecordOwnershipContext.ForChild(row)", "if (!owner.IsOwned)"),
        // Task 037b b3a (uac-r2 b3a ruling 1d): the run job's priority links, written as the application by the fixed-body link writer
        // (its only caller is the run job). Its owner comes from the resolver over ForChild(row) (from-right, to-right, family stamp), the
        // same question as a caller-made link; any answer that is not Owned throws and nothing is written.
        new("IpWizardLinkWriter.cs", "sprk_iprightlink", 1, "IpWizardLinkWriter.WriteOneAsync",
            "RecordOwnershipContext.ForChild(row)", "if (!owner.IsOwned)"),
        // Task 063 (slice 063a; contract §3.3 W3): the rules engine's renewal period row, written app-only by the W3 writer (its callers
        // pinned empty until rules task 405, IpRenewalPeriodWriterCallerGuardTests). Its owner comes from the resolver over ForChild(row) (the
        // right and the family stamp, secure-if-any), resolved at write time; any answer that is not Owned is refused
        // (ip_renewal.owner_unresolved) and nothing is written.
        new("IpRenewalPeriodWriter.cs", "sprk_iprenewal", 1, "IpRenewalPeriodWriter.CreateAsync",
            "RecordOwnershipContext.ForChild(row)", "if (!owner.IsOwned)"),
    ];

    /// <summary>The IP writers the scanner cannot see, each with the resolver call it must make.</summary>
    internal static readonly IReadOnlyList<IpWriter> UnscannedIpWriters =
    [
        new("RecordCreationService.cs", "RecordCreationService (Create, the one-member pair, Repair; the 037 member writer)",
            "ForRow(table, ...)", "ResolveOwnerAsync("),
        new("IpKeyFieldChange.ParentMove.cs", "IpKeyFieldChange (a right's change of its family or parent, a re-file)", "ReparentAsync(table, ...)", "ReparentAsync("),
    ];

    [Fact(DisplayName = "Task 038: every scanned create of an IP owner table is censused, and every IP writer asks the resolver")]
    public void EveryIpCreate_IsCensused_AndRoutesThroughTheResolver()
    {
        var problems = Problems(RecordOwnerAssignmentCensusTests.ServerFiles(), Census, UnscannedIpWriters);
        Assert.True(problems.Count == 0, "IP create census (task 038):\n" + string.Join("\n", problems));
    }

    /// <summary>The census findings over <paramref name="files"/> (file name → source).</summary>
    internal static IReadOnlyList<string> Problems(
        IReadOnlyDictionary<string, string> files, IReadOnlyList<IpCreate> census, IReadOnlyList<IpWriter> unscanned)
    {
        var actual = RecordOwnerAssignmentCensusTests.ScanSites(files, RecordOwnershipResolver.IpOwnerTables.ToArray());

        var problems = new List<string>();
        foreach (var ((file, table), lines) in actual)
        {
            var entry = census.FirstOrDefault(c => c.FileName == file && string.Equals(c.Table, table, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
                problems.Add($"{file}: an unlisted create of {table} (lines {string.Join(", ", lines)})");
            else if (entry.Count != lines.Count)
                problems.Add($"{file}: {lines.Count} create(s) of {table}, the census lists {entry.Count}");
        }
        foreach (var stale in census.Where(c => !actual.Keys.Any(k => k.File == c.FileName && string.Equals(k.Table, c.Table, StringComparison.OrdinalIgnoreCase))))
            problems.Add($"{stale.FileName}: the census lists a create of {stale.Table} that is gone");

        foreach (var writer in unscanned)
        {
            if (!files.TryGetValue(writer.FileName, out var code))
                problems.Add($"{writer.FileName}: listed as an IP writer but not found");
            else if (!code.Contains(writer.ResolverCall, StringComparison.Ordinal))
                problems.Add($"{writer.FileName}: an IP writer that no longer calls {writer.ResolverCall.TrimEnd('(')}");
        }
        foreach (var create in census)
        {
            if (!files.TryGetValue(create.FileName, out var code) || !Regex.IsMatch(code, @"\b(ResolveOwnerAsync|ReparentAsync)\s*\("))
                problems.Add($"{create.FileName}: creates {create.Table} but asks the resolver nothing");
            else if (!code.Contains(create.QuestionBuilder, StringComparison.Ordinal))
                problems.Add($"{create.FileName}: creates {create.Table} but no longer asks {create.QuestionBuilder}");
            else if (!code.Contains(create.OwnedOnly, StringComparison.Ordinal))
                problems.Add($"{create.FileName}: creates {create.Table} but no longer refuses a non-Owned answer ({create.OwnedOnly})");
        }
        return problems;
    }

    [Fact(DisplayName = "Task 038 control: a seeded unlisted IP create is found; a non-IP create is not")]
    public void Detector_MustFireAndMustNotFire()
    {
        var seeded = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SeededIpWriter.cs"] = "class X { void M() { var e = new Entity(\"sprk_ipfamily\"); } }",
            ["SeededOtherWriter.cs"] = "class Y { void M() { var e = new Entity(\"sprk_matter\"); } }",
        };
        var sites = RecordOwnerAssignmentCensusTests.ScanSites(seeded, RecordOwnershipResolver.IpOwnerTables.ToArray());
        Assert.True(sites.ContainsKey(("SeededIpWriter.cs", "sprk_ipfamily")), "a seeded create of sprk_ipfamily must be found");
        Assert.DoesNotContain(sites.Keys, k => k.File == "SeededOtherWriter.cs");
    }

    [Fact(DisplayName = "Task 038 must fire: the run row's create without its ForChild question, or without the non-Owned refusal, is found; the listed shape passes")]
    public void TheRunRowCreate_MustFireAndMustNotFire()
    {
        const string ownedOnly = "if (!owner.IsOwned) { return Refused(owner); } owner.ApplyTo(row);";
        const string ask = "var owner = await _ownership.ResolveOwnerAsync(RecordOwnershipContext.ForChild(row) with { }, ct);";
        static Dictionary<string, string> Writer(string body) => new(StringComparer.Ordinal)
        {
            ["IpWizardRunWriter.cs"] = "class W { internal const string Table = \"sprk_ipwizardrun\"; async Task M() { var row = new Entity(Table); "
                + body + " await _entities.CreateAsync(row, ct); } }",
        };
        var none = Array.Empty<IpWriter>();
        // The control's world holds the run writer only, so it is held to the run row's entry (task 037b b3a added the link writer's).
        var runRow = Census.Where(c => c.FileName == "IpWizardRunWriter.cs").ToList();

        // Must not fire: the listed shape (the ForChild question and the non-Owned refusal).
        Assert.Empty(Problems(Writer(ask + " " + ownedOnly), runRow, none));
        // Must fire: the run row's create is not listed.
        Assert.Contains(Problems(Writer(ask + " " + ownedOnly), Array.Empty<IpCreate>(), none), p => p.Contains("unlisted create of sprk_ipwizardrun", StringComparison.Ordinal));
        // Must fire: the writer writes whatever the resolver answered (no non-Owned refusal).
        Assert.Contains(Problems(Writer(ask + " owner.ApplyTo(row);"), Census, none), p => p.Contains("non-Owned", StringComparison.Ordinal));
        // Must fire: the writer asks another question (content-of, parents-only).
        Assert.Contains(Problems(Writer(ask.Replace("ForChild(row)", "ContentOf(Table, id)", StringComparison.Ordinal) + " " + ownedOnly), Census, none),
            p => p.Contains("no longer asks", StringComparison.Ordinal));
        // Must fire: the writer asks the resolver nothing.
        Assert.Contains(Problems(Writer(ownedOnly), Census, none), p => p.Contains("asks the resolver nothing", StringComparison.Ordinal));
    }
}
