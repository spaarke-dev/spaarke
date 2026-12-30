using System.Text.RegularExpressions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: the application writes a filing type for an IP administrator (<c>IpAdminService.ChangeFilingTypeAsync</c>). That write is tied to the role:
/// <list type="bullet">
/// <item>it is the only application write of <c>sprk_ipfilingtype_ref</c> in the BFF, and its columns are the three firm columns, pinned here literally;</item>
/// <item>only the route's handler calls it, with the administrator of the filter's decision (<c>IpAdministratorAuthorizationFilter.DecisionOf</c>);</item>
/// <item>the handler is mapped once, on the group that carries <c>AddIpAdministratorAuthorizationFilter</c>.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with controls for a second writer, a second caller, a handler without the decision and a route outside the group.
/// </summary>
/// <remarks>That nothing is written without the decision, and exactly the named columns with it, is the behaviour tests' (<c>IpAdminEndpointsTests</c>).</remarks>
public class IpFilingTypeAdministratorWriteGuardTests
{
    private const string Write = nameof(IpAdminService.ChangeFilingTypeAsync);

    private static readonly string EndpointsFile =
        Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", "Api", "Ip", "IpAdminEndpoints.cs");

    /// <summary>The methods that name the table and call an application write.</summary>
    private static List<string> Writers(IReadOnlyCollection<Type> types)
    {
        var naming = IlCallScan.StringLoads(types).Where(l => l.Value == FilingTypeTable).Select(l => Name(l.Caller, l.CallerMethod)).ToHashSet(StringComparer.Ordinal);
        return [.. IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType is { } target && target != typeof(IDataverseUserClient) && IpStageChangeAppWriteGuardTests.IsDataClient(target.FullName ?? target.Name)
                        && IpStageChangeAppWriteGuardTests.IsWriteName(r.Target.Name))
            .Select(r => Name(r.Caller, r.CallerMethod)).Where(naming.Contains).Distinct().Order(StringComparer.Ordinal)];
    }

    private const string FilingTypeTable = "sprk_ipfilingtype_ref";

    private static List<string> Callers(IEnumerable<Type> types) =>
        [.. IlCallScan.MethodReferences(types).Where(r => r.Target.DeclaringType == typeof(IpAdminService) && r.Target.Name == Write)
            .Select(r => Name(r.Caller, r.CallerMethod)).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>Which of <paramref name="callers"/> do not ask the filter's decision.</summary>
    private static List<string> WithoutTheDecision(IEnumerable<Type> types, IEnumerable<string> callers)
    {
        var asking = IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(IpAdministratorAuthorizationFilter) && r.Target.Name == nameof(IpAdministratorAuthorizationFilter.DecisionOf))
            .Select(r => Name(r.Caller, r.CallerMethod)).ToHashSet(StringComparer.Ordinal);
        return [.. callers.Where(c => !asking.Contains(c))];
    }

    private static string Name(Type caller, System.Reflection.MethodBase method) => $"{IlCallScan.Outermost(caller).Name}.{IlCallScan.SourceMethodName(caller, method)}";

    /// <summary>Whether <paramref name="code"/> maps the handler once, on a group that carries the administrator filter.</summary>
    private static bool MappedBehindTheFilter(string code)
    {
        var maps = Regex.Matches(code, @"\b(?<group>\w+)\s*\.\s*Map\w+\(\s*""[^""]*""\s*,\s*" + Write + @"\s*\)");
        return maps.Count == 1
               && Regex.IsMatch(code, @"\bvar\s+" + maps[0].Groups["group"].Value + @"\s*=\s*app\s*\.\s*MapGroup\([^;]*\.\s*AddIpAdministratorAuthorizationFilter\(\s*\)[^;]*;");
    }

    private static readonly Type[] Fixtures = [typeof(IpFilingTypeSecondWriterFixture), typeof(IpFilingTypeCallerWithoutTheDecisionFixture)];

    [Fact(DisplayName = "IP filing type: the columns the application writes are exactly the three firm columns")]
    public void TheColumnsAreTheThreeFirmColumns() =>
        Assert.Equal(["sprk_firmnameoverride", "sprk_firmsuffixoverride", "sprk_ishidden"], IpAdminService.FirmColumns.Order(StringComparer.Ordinal));

    [Fact(DisplayName = "IP filing type: the application's one write of the table is called by the administrator's route only, with the filter's decision")]
    public void TheWriteIsTheAdministratorsRouteOnly()
    {
        var bff = typeof(Program).Assembly.GetTypes();
        string[] handler = [$"{nameof(IpAdminEndpoints)}.{Write}"];

        Assert.Equal([$"{nameof(IpAdminService)}.{Write}"], Writers(bff));
        Assert.Equal(handler, Callers(bff));
        Assert.Empty(WithoutTheDecision(bff, handler));
        Assert.True(MappedBehindTheFilter(SourceScan.CodeText(SourceScan.ReadLines(EndpointsFile))), "The route is not mapped once on the group behind AddIpAdministratorAuthorizationFilter.");
    }

    [Fact(DisplayName = "IP filing type controls: a second writer, a caller without the decision and a route outside the group fire")]
    public void Controls()
    {
        Assert.Equal([$"{nameof(IpFilingTypeSecondWriterFixture)}.Rename"], Writers(Fixtures));
        var callers = Callers(Fixtures);
        Assert.Equal([$"{nameof(IpFilingTypeCallerWithoutTheDecisionFixture)}.Change"], callers);
        Assert.Equal(callers, WithoutTheDecision(Fixtures, callers));

        var code = SourceScan.CodeText(SourceScan.ReadLines(EndpointsFile));
        Assert.False(MappedBehindTheFilter(code.Replace(".AddIpAdministratorAuthorizationFilter()", string.Empty, StringComparison.Ordinal)));
        Assert.False(MappedBehindTheFilter(code.Replace("admin.MapPatch(", "app.MapPatch(", StringComparison.Ordinal)));
        Assert.False(MappedBehindTheFilter(code + $"other.MapPatch(\"/filing-types/{{id:guid}}\", {Write})"));
    }
}

// CONTROL FIXTURES for IpFilingTypeAdministratorWriteGuardTests: never called. The guard scans the BFF, so they are not themselves violations.

/// <summary>MUST FIRE: another application write of the table.</summary>
internal static class IpFilingTypeSecondWriterFixture
{
    internal static Task Rename(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.UpdateAsync("sprk_ipfilingtype_ref", id, new Dictionary<string, object> { ["sprk_firmnameoverride"] = "x" }, ct);

    internal static Task<Microsoft.Xrm.Sdk.Entity> Read(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.RetrieveAsync("sprk_ipfilingtype_ref", id, ["sprk_name"], ct);
}

/// <summary>MUST FIRE: the shared write, without the administrator the filter decided.</summary>
internal static class IpFilingTypeCallerWithoutTheDecisionFixture
{
    internal static Task Change(IDataverseUserClient user, IGenericEntityService entities, Guid id, CancellationToken ct) =>
        IpAdminService.ChangeFilingTypeAsync(id, default, user, entities, id, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "x", ct);
}
