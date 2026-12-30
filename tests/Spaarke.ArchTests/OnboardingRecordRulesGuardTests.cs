using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The record rules in the onboarding job (spaarke-data-onboarding-r1 task 034 slice 8b): the registry that knows no owner, and the
/// principal of the validation, are used by the validation stage only, and the two reserved business units whose names are fixed have the
/// names the BFF gives them. The row that the validation has judged goes to the record rules and nowhere else.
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
        var callers = CallersOf(target => target.DeclaringType?.FullName == Rules && target.Name is "get_UnderBatchParent" or "Deconstruct").Where(type => type != Rules).ToList();

        Assert.NotEmpty(callers); // the scan sees the check that uses it
        Assert.All(callers, caller => Assert.True(IsValidation(caller), $"{caller} uses the record rules that know no owner; only the validation may"));
        Assert.All(CallersOf(target => target.DeclaringType?.FullName == Registries && target.Name == "WithoutOwner"), caller => Assert.Equal(Registries, caller));
    }

    [Fact(DisplayName = "Onboarding: the owner answers kept for a validation are used by the validation stage only")]
    public void TheKeptOwnerAnswers_AreUsedByTheValidationOnly()
    {
        var callers = CallersOf(target => target.DeclaringType?.FullName == Validate + ".OwnerAnswers");

        Assert.NotEmpty(callers);
        Assert.All(callers, caller => Assert.True(IsValidation(caller), $"{caller} uses the owner answers of a validation; a load asks anew"));
    }

    [Fact(DisplayName = "Onboarding: only the validation stage judges rows as a system principal")]
    public void TheSystemPrincipal_IsMadeByTheValidationOnly()
    {
        var makers = CallersOf(target => target is ConstructorInfo && target.DeclaringType == typeof(InvariantPrincipal.SystemPrincipal));

        Assert.NotEmpty(makers);
        Assert.All(makers, maker => Assert.True(IsValidation(maker), $"{maker} makes a system principal; a load writes as a Migration"));
    }

    [Fact(DisplayName = "Onboarding: the row that is judged goes to the registry and the owner rule only, and no member hands it out")]
    public void TheJudgedRow_StaysInTheCheck()
    {
        var check = OnboardingJobHostAssembly.Value.GetType(Validate + ".Checks.InvariantCheck", throwOnError: true)!;
        var to = HandedTo(check).Where(JudgesTheRow).Select(target => target.Name).Distinct().Order(StringComparer.Ordinal);

        Assert.Equal([nameof(RecordInvariantRegistry.EvaluateAsync), nameof(OwnerCheck.FactsNeeded)], to);
        Assert.Empty(RowLeaves(check));
    }

    [Theory(DisplayName = "Onboarding guard control (must fire): a judged row that leaves its class")]
    [InlineData(typeof(HandsTheRowToASender))]
    [InlineData(typeof(HandsTheRowToTheSeam))]
    [InlineData(typeof(HandsTheColumnsToASender))]
    [InlineData(typeof(HandsTheRowToADelegate))]
    [InlineData(typeof(WritesTheRowAsJson))]
    [InlineData(typeof(ReturnsTheRow))]
    public void Control_ARowThatLeaves_IsFound(Type sample) => Assert.NotEmpty(RowLeaves(sample));

    [Fact(DisplayName = "Onboarding guard control (must not fire): a row that is judged and listed in its own class")]
    public void Control_ARowThatStays_IsNotFound() => Assert.Empty(RowLeaves(typeof(JudgesARow)));

    /// <summary>Where a row, a list of rows or its columns leave <paramref name="type"/>. Not seen: a row passed as a plain object.</summary>
    private static List<string> RowLeaves(Type type) =>
    [
        .. HandedTo(type).Where(target => !JudgesTheRow(target) && !IsPlumbing(target)).Select(target => $"{type.Name} hands a row to {IlCallScan.Describe(target)}"),
        .. type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsPrivate && !method.Name.Contains('<')
                && method.GetParameters().Select(parameter => parameter.ParameterType).Append(method.ReturnType).Any(CarriesARow))
            .Select(method => $"{type.Name}.{method.Name} hands a row out"),
    ];

    /// <summary>The methods outside <paramref name="type"/> that take a row from it.</summary>
    private static List<MethodBase> HandedTo(Type type)
    {
        var own = IlCallScan.WithNested(type).ToHashSet();
        return [.. IlCallScan.MethodReferences(own).Select(call => call.Target)
            .Where(target => target.GetParameters().Any(parameter => CarriesARow(parameter.ParameterType)))
            .Where(target => target.DeclaringType is not { } to || !own.Contains(to.IsConstructedGenericType ? to.GetGenericTypeDefinition() : to))];
    }

    private static bool JudgesTheRow(MethodBase target) =>
        ((target.DeclaringType == typeof(IRecordInvariantRegistry) || target.DeclaringType == typeof(RecordInvariantRegistry)) && target.Name == nameof(RecordInvariantRegistry.EvaluateAsync))
        || (target.DeclaringType == typeof(OwnerCheck) && target.Name == nameof(OwnerCheck.FactsNeeded));

    /// <summary>What holds or lists rows: the row's own types, collections, LINQ, tasks and what the compiler makes. A call of a delegate is
    /// none of it: nobody can tell what stands behind it.</summary>
    private static bool IsPlumbing(MethodBase target) => target.DeclaringType is { } type
        && !(typeof(Delegate).IsAssignableFrom(type) && target.Name == "Invoke")
        && (type == typeof(Entity) || type == typeof(InvariantRow) || type.Name.StartsWith('<')
            || type.Namespace is "System" or "System.Linq" or "System.Threading.Tasks" or "System.Runtime.CompilerServices"
            || type.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true);

    private static bool CarriesARow(Type type) =>
        type == typeof(Entity) || type == typeof(InvariantRow) || type == typeof(AttributeCollection)
        || (type.HasElementType && CarriesARow(type.GetElementType()!))
        || (type.IsGenericType && type.GetGenericArguments().Any(CarriesARow))
        || (type.IsNestedPrivate && !type.IsGenericParameter
            && type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Any(property => property.PropertyType is var held
                && (held == typeof(Entity) || held == typeof(InvariantRow))));

    // The samples are compiled, never run.
    private static class Sender
    {
        internal static void Send(Entity row) => _ = row;

        internal static void SendColumns(AttributeCollection columns) => _ = columns;
    }

    private static class HandsTheRowToASender { private static void Run(Entity row) => Sender.Send(row); }

    private static class HandsTheRowToTheSeam { private static Task Run(IGenericEntityService rows, Entity row) => rows.CreateAsync(row, default); }

    private static class HandsTheColumnsToASender { private static void Run(Entity row) => Sender.SendColumns(row.Attributes); }

    private static class HandsTheRowToADelegate { private static void Run(Action<Entity> send, Entity row) => send(row); }

    private static class WritesTheRowAsJson { private static string Run(Entity row) => System.Text.Json.JsonSerializer.Serialize(row); }

    private static class ReturnsTheRow { internal static Entity Run() => new("sprk_matter"); }

    private static class JudgesARow
    {
        private static async Task<int> Run(RecordInvariantRegistry registry, InvariantWriteContext context)
        {
            var row = new InvariantRow(new Entity("sprk_matter") { ["sprk_mattername"] = "x" }, InvariantOperation.Create);
            List<InvariantRow> rows = [row];
            var found = await registry.EvaluateAsync("sprk_matter", [.. rows.Where(one => one.Row.Contains("sprk_mattername"))], context, default);
            return found.Count;
        }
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
