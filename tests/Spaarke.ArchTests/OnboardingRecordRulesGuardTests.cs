using System.Reflection;
using System.Text.RegularExpressions;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The record rules in the onboarding job (spaarke-data-onboarding-r1 task 034 slice 8b): the registry that knows no owner, and the
/// principal of the validation, are used by the validation stage only, and the two reserved business units whose names are fixed have the
/// names the BFF gives them.
/// </summary>
/// <remarks>Read is the compiled job (<see cref="IlCallScan"/>) and, for the names, the source of both. Enforced by: this ArchTest (CI and
/// the Stop hook).</remarks>
public class OnboardingRecordRulesGuardTests
{
    private const string Validate = "Sprk.Onboarding.Job.Stages.Validate";
    private const string Rules = "Sprk.Onboarding.Job.Stages.Rows.RecordRules";
    private const string Registries = "Sprk.Onboarding.Job.Stages.Rows.RecordRuleRegistries";
    private const string Scopes = "src/server/services/Sprk.Onboarding.Job/Stages/Rows/Facts/BusinessUnitScopes.cs";

    private static readonly Lazy<List<(string Caller, MethodBase Target)>> Calls = new(() =>
        [.. IlCallScan.MethodReferences(OnboardingJobHostAssembly.Value.GetTypes()).Select(call => (IlCallScan.Outermost(call.Caller).FullName!, call.Target))]);

    private static List<string> CallersOf(Func<MethodBase, bool> isTarget) =>
        [.. Calls.Value.Where(call => isTarget(call.Target)).Select(call => call.Caller).Distinct().Order(StringComparer.Ordinal)];

    private static bool IsValidation(string type) => type.StartsWith(Validate + ".", StringComparison.Ordinal);

    [Fact(DisplayName = "Onboarding: the record rules without an owner are used by the validation stage only")]
    public void TheRegistryWithoutAnOwner_IsUsedByTheValidationOnly()
    {
        var callers = CallersOf(target => target.DeclaringType?.FullName == Rules && target.Name == "get_UnderBatchParent").Where(type => type != Rules).ToList();

        Assert.NotEmpty(callers); // the scan sees the check that uses it
        Assert.All(callers, caller => Assert.True(IsValidation(caller), $"{caller} uses the record rules that know no owner; only the validation may"));
        Assert.All(CallersOf(target => target.DeclaringType?.FullName == Registries && target.Name == "WithoutOwner"), caller => Assert.Equal(Registries, caller));
    }

    [Fact(DisplayName = "Onboarding: only the validation stage judges rows as a system principal")]
    public void TheSystemPrincipal_IsMadeByTheValidationOnly()
    {
        var makers = CallersOf(target => target is ConstructorInfo && target.DeclaringType == typeof(InvariantPrincipal.SystemPrincipal));

        Assert.NotEmpty(makers);
        Assert.All(makers, maker => Assert.True(IsValidation(maker), $"{maker} makes a system principal; a load writes as a Migration"));
    }

    [Theory(DisplayName = "Onboarding: the reserved business units with fixed names have the names of the BFF")]
    [InlineData("ExternalCollaborators", "src/server/api/Sprk.Bff.Api/Services/ExternalAccess/ExternalCollaboratorPlacement.cs", "BusinessUnitName")]
    [InlineData("OntologyWriter", "src/server/api/Sprk.Bff.Api/Services/Onboarding/FallbackTeamCheck.cs", "OntologyWriterBusinessUnitName")]
    public void TheFixedNames_AreTheBffs(string name, string bffFile, string bffName) => Assert.Equal(ConstantIn(bffFile, bffName), ConstantIn(Scopes, name));

    private static string ConstantIn(string file, string name)
    {
        var source = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, file));
        var match = Regex.Match(source, $@"\bconst string {name} = ""(?<value>[^""]+)"";");
        Assert.True(match.Success, $"{file} has no constant {name}");
        return match.Groups["value"].Value;
    }
}
