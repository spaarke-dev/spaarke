using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Procedures;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ebilling-r1 ISS-080 (#4432, uac-r2 ruling 2026-12-22): the Procedure owner question
/// (<see cref="RecordOwnershipContext.ForProcedure"/>, the only setter of <c>ProcedureRow</c>) is built by
/// <c>ProcedureService.OwnerQuestionOf</c> only, and that is called by the Procedure create and the version create only. No other
/// writer may take the restricted-content owner team for these tables. Modelled on <see cref="RulesChangeSetOwnerCallerGuardTests"/>.
/// Enforced by: this guard (Stop hook and CI). IL, so a call in a lambda or a state machine counts and a <c>nameof</c> does not
/// (<see cref="IlCallScan"/>).
/// </summary>
public class ProcedureOwnerCallerGuardTests
{
    private static readonly IReadOnlyList<(Type Target, string TargetMethod, Type Caller, string CallerMethod)> AllowList = new[]
    {
        (typeof(RecordOwnershipContext), nameof(RecordOwnershipContext.ForProcedure), typeof(ProcedureService), nameof(ProcedureService.OwnerQuestionOf)),
        (typeof(ProcedureService), nameof(ProcedureService.OwnerQuestionOf), typeof(ProcedureService), nameof(ProcedureService.CreateAsync)),
        (typeof(ProcedureService), nameof(ProcedureService.OwnerQuestionOf), typeof(ProcedureService), nameof(ProcedureService.CreateVersionAsync)),
    };

    private static readonly (Type Type, string Method)[] Targets = AllowList.Select(a => (a.Target, a.TargetMethod)).Distinct().ToArray();

    [Fact(DisplayName = "ISS-080: only ProcedureService's two create paths ask the Procedure owner question")]
    public void OnlyTheProcedureCreatePathsAskTheProcedureOwnerQuestion()
    {
        var calls = CallsOf(typeof(Program).Assembly.GetTypes());

        var outside = calls.Where(c => !AllowList.Contains(c))
            .Select(c => $"{c.Caller.FullName}.{c.CallerMethod} -> {c.Target.Name}.{c.TargetMethod}")
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Assert.True(outside.Length == 0,
            "The Procedure owner question (the customer's restricted-content owner team, ISS-080) is ProcedureService's create paths' only. "
            + "Every other row asks its own question (ForRow / ForChild). Not on the list:\n" + string.Join("\n", outside));

        var stale = AllowList.Where(a => !calls.Contains(a)).Select(a => $"{a.Caller.Name}.{a.CallerMethod} -> {a.TargetMethod}").ToArray();
        Assert.True(stale.Length == 0, "An allow-list entry is no longer a call (the scan lost its signal, or remove it): " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "ISS-080 control: a direct or lambda call of the Procedure question is found; ForRow and a nameof are not")]
    public void Detector_MustFireAndMustNotFire()
    {
        var fixtures = new[]
        {
            typeof(ProcedureOwnerControlDirectCaller), typeof(ProcedureOwnerControlLambdaCaller), typeof(ProcedureOwnerControlServiceCaller),
            typeof(ProcedureOwnerControlForRowCaller), typeof(ProcedureOwnerControlNameOnly),
        };

        var found = CallsOf(fixtures.SelectMany(IlCallScan.WithNested)).Select(c => c.Caller.Name)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(
            new[] { nameof(ProcedureOwnerControlDirectCaller), nameof(ProcedureOwnerControlLambdaCaller), nameof(ProcedureOwnerControlServiceCaller) },
            found);
    }

    private static IReadOnlyList<(Type Target, string TargetMethod, Type Caller, string CallerMethod)> CallsOf(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType is { } declaring && Targets.Contains((declaring, r.Target.Name)))
            .Select(r => (r.Target.DeclaringType!, r.Target.Name, IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)))
            .ToArray();
}

internal static class ProcedureOwnerControlDirectCaller
{
    public static RecordOwnershipContext Ask() => RecordOwnershipContext.ForProcedure("sprk_procedure", null);
}

internal static class ProcedureOwnerControlLambdaCaller
{
    public static Func<RecordOwnershipContext> Ask() => () => RecordOwnershipContext.ForProcedure("sprk_procedureversion", null);
}

internal static class ProcedureOwnerControlServiceCaller
{
    public static RecordOwnershipContext Ask() => ProcedureService.OwnerQuestionOf("sprk_procedure", null);
}

internal static class ProcedureOwnerControlForRowCaller
{
    public static RecordOwnershipContext Ask() =>
        RecordOwnershipContext.ForRow("sprk_procedure", Array.Empty<KeyValuePair<string, RecordOwnershipParent?>>());
}

internal static class ProcedureOwnerControlNameOnly
{
    public static string Ask() => nameof(RecordOwnershipContext.ForProcedure) + nameof(ProcedureService.OwnerQuestionOf);
}
