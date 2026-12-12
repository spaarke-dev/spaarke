using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Store;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 Q-700-1 (owner 2026-12-10, uac-r2 condition 3): the Official rules release owner — the product content
/// owner team in the ROOT business unit — is asked for by the release importer ONLY, and only for its two row kinds. Every other
/// question about a hard-deny row keeps the restricted-content rule, so an answer in the root still refuses. NOT checked here or
/// anywhere: that the bundle was authored by Spaarke (the importer gives every imported release this owner; task-210 known limit K1),
/// and the <c>officialRulesRelease: true</c> literal passed to the private <c>StageCreateFlipAsync</c> (K3, accepted).
/// Pinned here by compiled call site:
/// <list type="bullet">
/// <item><see cref="RecordOwnershipContext.ForOfficialRulesRelease"/> (the only setter of <c>OfficialRulesRelease</c>, which is
/// <c>private init</c>) is called by <c>ReleaseImporter.OwnerQuestionOf</c> (the release row; it takes no scope) and
/// <c>StoredFileService.OfficialRulesReleaseQuestionOf</c> (the bundle file's question) and nothing else.</item>
/// <item><see cref="StoredFileService.CreateOfficialRulesReleaseFileAsync"/> is called by <c>ReleaseImporter.StoreFileAsync</c>
/// and nothing else; it alone passes <c>officialRulesRelease: true</c> to <c>StageCreateFlipAsync</c>, which reaches
/// <c>OfficialRulesReleaseQuestionOf</c> only through <c>AskOfficialRulesReleaseOwnerAsync</c>, the one method that asks the resolver
/// the Official question (review K3; <see cref="HardDenyOwnershipQuestionGuardTests"/> accepts the Official builder for that method alone).</item>
/// <item><c>ReleaseImporter.OwnerQuestionOf</c> is called by <c>ReleaseImporter.CreateRowAsync</c> only, and
/// <see cref="ProductContentOwnerTeam.IdentifyAsync"/> (internal) by the resolver's <c>OfficialRulesReleaseOwnerAsync</c> only, which
/// only <c>ResolveOwnerOnlyAsync</c> reaches, behind the <c>OfficialRulesRelease</c> flag (adversarial review F2: no route to the
/// team that skips the flag).</item>
/// </list>
/// Enforced by: this guard (Stop hook and CI). IL, so a call in a lambda or a state machine counts and a <c>nameof</c> does not
/// (<see cref="IlCallScan"/>); a caller is pinned by its source method.
/// </summary>
public class OfficialRulesReleaseOwnerCallerGuardTests
{
    private const string QuestionOf = "OfficialRulesReleaseQuestionOf";

    /// <summary>The one method that puts the Official question to the resolver; <c>StageCreateFlipAsync</c> is its only caller.</summary>
    internal const string AskOfficial = "AskOfficialRulesReleaseOwnerAsync";

    private static readonly IReadOnlyList<(Type Target, string TargetMethod, Type Caller, string CallerMethod)> AllowList = new[]
    {
        (typeof(RecordOwnershipContext), nameof(RecordOwnershipContext.ForOfficialRulesRelease), typeof(ReleaseImporter), nameof(ReleaseImporter.OwnerQuestionOf)),
        (typeof(RecordOwnershipContext), nameof(RecordOwnershipContext.ForOfficialRulesRelease), typeof(StoredFileService), QuestionOf),
        (typeof(StoredFileService), QuestionOf, typeof(StoredFileService), AskOfficial),
        (typeof(StoredFileService), AskOfficial, typeof(StoredFileService), "StageCreateFlipAsync"),
        (typeof(StoredFileService), nameof(StoredFileService.CreateOfficialRulesReleaseFileAsync), typeof(ReleaseImporter), "StoreFileAsync"),
        (typeof(ReleaseImporter), nameof(ReleaseImporter.OwnerQuestionOf), typeof(ReleaseImporter), "CreateRowAsync"),
        (typeof(ProductContentOwnerTeam), nameof(ProductContentOwnerTeam.IdentifyAsync), typeof(RecordOwnershipResolver), OwnerAnswer),
        (typeof(RecordOwnershipResolver), OwnerAnswer, typeof(RecordOwnershipResolver), "ResolveOwnerOnlyAsync"),
    };

    /// <summary>The resolver's answer for the Official question: reached only from its one decision entry, and the only reader of the team.</summary>
    private const string OwnerAnswer = "OfficialRulesReleaseOwnerAsync";

    private static readonly (Type Type, string Method)[] Targets = AllowList.Select(a => (a.Target, a.TargetMethod)).Distinct().ToArray();

    [Fact(DisplayName = "Q-700-1: only the release importer reaches the Official rules release owner (root product content team)")]
    public void OnlyTheReleaseImporterReachesTheOfficialReleaseOwner()
    {
        var calls = CallsOf(typeof(Program).Assembly.GetTypes(), Targets);

        var outside = calls
            .Where(c => !AllowList.Any(a => a.Target == c.Target && a.TargetMethod == c.TargetMethod && a.Caller == c.Caller && a.CallerMethod == c.CallerMethod))
            .Select(c => $"{c.Caller.FullName}.{c.CallerMethod} -> {c.Target.Name}.{c.TargetMethod}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(outside.Length == 0,
            "The Official rules release owner (the product content owner team in the ROOT business unit, Q-700-1) is the release "
            + "importer's only. Every other hard-deny row asks its own question (ForRow / RuleSetService.ContentOwnerContext), which "
            + "refuses an answer in the root. Not on the list:\n" + string.Join("\n", outside));

        var stale = AllowList
            .Where(a => !calls.Any(c => c.Target == a.Target && c.TargetMethod == a.TargetMethod && c.Caller == a.Caller && c.CallerMethod == a.CallerMethod))
            .Select(a => $"{a.Caller.Name}.{a.CallerMethod} -> {a.TargetMethod}")
            .ToArray();
        Assert.True(stale.Length == 0, "An allow-list entry is no longer a call (the scan lost its signal, or remove it): " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "Q-700-1 control: a direct or lambda call of the Official question is found; ForRow and a nameof are not")]
    public void Detector_MustFireAndMustNotFire()
    {
        var fixtures = new[]
        {
            typeof(OfficialReleaseControlDirectCaller), typeof(OfficialReleaseControlLambdaCaller),
            typeof(OfficialReleaseControlForRowCaller), typeof(OfficialReleaseControlNameOnly),
        };
        var found = CallsOf(fixtures.SelectMany(IlCallScan.WithNested), Targets)
            .Select(c => c.Caller.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(new[] { nameof(OfficialReleaseControlDirectCaller), nameof(OfficialReleaseControlLambdaCaller) }, found);
    }

    private static IReadOnlyList<(Type Target, string TargetMethod, Type Caller, string CallerMethod)> CallsOf(
        IEnumerable<Type> types, IReadOnlyCollection<(Type Type, string Method)> targets) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType is { } declaring && targets.Contains((declaring, r.Target.Name)))
            .Select(r => (r.Target.DeclaringType!, r.Target.Name, IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)))
            .ToArray();
}

internal static class OfficialReleaseControlDirectCaller
{
    public static RecordOwnershipContext Ask() => RecordOwnershipContext.ForOfficialRulesRelease("sprk_ruleset");
}

internal static class OfficialReleaseControlLambdaCaller
{
    public static Func<RecordOwnershipContext> Ask() => () => RecordOwnershipContext.ForOfficialRulesRelease("sprk_storedfile");
}

internal static class OfficialReleaseControlForRowCaller
{
    public static RecordOwnershipContext Ask() =>
        RecordOwnershipContext.ForRow("sprk_ruleset", Array.Empty<KeyValuePair<string, RecordOwnershipParent?>>());
}

internal static class OfficialReleaseControlNameOnly
{
    public static string Ask() => nameof(RecordOwnershipContext.ForOfficialRulesRelease) + nameof(StoredFileService.CreateOfficialRulesReleaseFileAsync);
}
