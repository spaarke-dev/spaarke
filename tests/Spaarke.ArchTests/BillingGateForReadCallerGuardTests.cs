using Sprk.Bff.Api.Services.Finance.Procedures;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ebilling-r1 084e fix round 2 (ontology-r1, 2026-11-12): <see cref="PolicyVersionValidator.TryPrepareBillingRuleForRead"/> is the billing gate's
/// display-only entry (no Error log, no <c>billing.rule.invalid</c> meter). If an evaluation path called it, a refused rule would silently lose its
/// FR-24 log and meter. So it may be called only from the record read models under <c>Sprk.Bff.Api.Services.Finance.Procedures</c>; every
/// evaluation calls <see cref="PolicyVersionValidator.TryPrepareBillingRule"/>. Enforced by: this guard (an IL scan of the BFF assembly, in CI and the
/// Stop hook), with a must-fire control (a fixture caller in another namespace) and a must-not-fire control (the read service's own call is seen and
/// allowed). Not covered: a call through reflection or a delegate built at run time.
/// <para>ebilling-r1 task 201 fix round 1 (ontology-r1): the Ontology gate has the same kind of read-side sibling,
/// <see cref="PolicyVersionValidator.TryPrepareForRead"/> (no <c>PolicyVersionInvalid</c> log, no <c>ontology.policy.invalid</c> meter), covered the same way:
/// only <c>FinanceSignalPolicies</c>, the per-request finance alert read, may call it; the nightly job and every evaluation call
/// <see cref="PolicyVersionValidator.TryPrepareForEvaluation"/>.</para>
/// </summary>
public sealed class BillingGateForReadCallerGuardTests
{
    private const string AllowedNamespace = "Sprk.Bff.Api.Services.Finance.Procedures";

    private static IReadOnlyList<string> ForReadCallersOutsideTheReadModels(IEnumerable<Type> types) =>
        ForReadCallers(types, nameof(PolicyVersionValidator.TryPrepareBillingRuleForRead))
            .Where(c => !InAllowedNamespace(c.Caller))
            .Select(c => $"{c.Caller.FullName}.{c.Method}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IEnumerable<(Type Caller, string Method)> ForReadCallers(IEnumerable<Type> types, string readMethodName) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(PolicyVersionValidator) && r.Target.Name == readMethodName)
            .Select(r => (IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)));

    private static bool InAllowedNamespace(Type type) =>
        type.Namespace is { } ns && (ns == AllowedNamespace || ns.StartsWith(AllowedNamespace + ".", StringComparison.Ordinal));

    [Fact(DisplayName = "084e: the billing gate's read entry (no log, no meter) is called only from the record read models, never from an evaluation path")]
    public void TryPrepareBillingRuleForRead_IsCalledOnlyFromTheRecordReadModels()
    {
        var offenders = ForReadCallersOutsideTheReadModels(typeof(Program).Assembly.GetTypes());

        Assert.True(offenders.Count == 0,
            "PolicyVersionValidator.TryPrepareBillingRuleForRead is for read-side display only; an evaluation must call TryPrepareBillingRule so a "
            + "refused rule is logged and metered (FR-24). Callers outside " + AllowedNamespace + ":\n" + string.Join("\n", offenders));
    }

    [Fact(DisplayName = "084e guard (must-not-fire): the rules-in-force read service's own call is seen and allowed")]
    public void TheReadServiceCall_IsSeen_AndAllowed()
    {
        var callers = ForReadCallers(typeof(Program).Assembly.GetTypes(), nameof(PolicyVersionValidator.TryPrepareBillingRuleForRead)).ToList();

        Assert.Contains(callers, c => c.Caller == typeof(RecordProcedureReadService));
        Assert.All(callers, c => Assert.True(InAllowedNamespace(c.Caller), $"{c.Caller.FullName}.{c.Method}"));
    }

    [Fact(DisplayName = "084e guard (must-fire): a caller outside the read models, such as an evaluation under Services/Signals, fails the guard")]
    public void ACallerOutsideTheReadModels_Fails()
    {
        var offenders = ForReadCallersOutsideTheReadModels([typeof(EvaluationThatCallsTheReadGate)]);

        Assert.Equal([$"{typeof(EvaluationThatCallsTheReadGate).FullName}.{nameof(EvaluationThatCallsTheReadGate.Judge)}"], offenders);
    }
}

/// <summary>
/// Task 201 fix round 1 (ontology-r1): <see cref="PolicyVersionValidator.TryPrepareForRead"/>, the Ontology gate's read-side entry, is called only
/// from <see cref="FinanceSignalPolicies"/>. Same IL scan, same two controls.
/// </summary>
public sealed class OntologyGateForReadCallerGuardTests
{
    private const string ReadMethod = nameof(PolicyVersionValidator.TryPrepareForRead);

    private static IReadOnlyList<(Type Caller, string Method)> Callers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(PolicyVersionValidator) && r.Target.Name == ReadMethod)
            .Select(r => (IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)))
            .Distinct()
            .ToList();

    private static IReadOnlyList<string> OutsideFinanceSignalPolicies(IEnumerable<Type> types) =>
        Callers(types)
            .Where(c => c.Caller != typeof(FinanceSignalPolicies))
            .Select(c => $"{c.Caller.FullName}.{c.Method}")
            .Order(StringComparer.Ordinal)
            .ToList();

    [Fact(DisplayName = "201 fix 1: the Ontology gate's read entry (no log, no meter) is called only from FinanceSignalPolicies, never from an evaluation path")]
    public void TryPrepareForRead_IsCalledOnlyFromFinanceSignalPolicies()
    {
        var offenders = OutsideFinanceSignalPolicies(typeof(Program).Assembly.GetTypes());

        Assert.True(offenders.Count == 0,
            "PolicyVersionValidator.TryPrepareForRead is for the per-request finance alert read only; an evaluation must call TryPrepareForEvaluation so a "
            + "refused policy version is logged and metered. Callers outside FinanceSignalPolicies:\n" + string.Join("\n", offenders));
    }

    [Fact(DisplayName = "201 fix 1 guard (must-not-fire): FinanceSignalPolicies' own call is seen and allowed")]
    public void TheFinanceSignalPoliciesCall_IsSeen_AndAllowed()
    {
        var callers = Callers(typeof(Program).Assembly.GetTypes());

        Assert.Contains(callers, c => c.Caller == typeof(FinanceSignalPolicies));
        Assert.Empty(OutsideFinanceSignalPolicies([typeof(FinanceSignalPolicies)]));
    }

    [Fact(DisplayName = "201 fix 1 guard (must-fire): a caller outside FinanceSignalPolicies, such as an evaluation, fails the guard")]
    public void ACallerOutsideFinanceSignalPolicies_Fails()
    {
        var offenders = OutsideFinanceSignalPolicies([typeof(EvaluationThatCallsTheOntologyReadGate)]);

        Assert.Equal([$"{typeof(EvaluationThatCallsTheOntologyReadGate).FullName}.{nameof(EvaluationThatCallsTheOntologyReadGate.Judge)}"], offenders);
    }
}

/// <summary>Must-fire fixture for <see cref="OntologyGateForReadCallerGuardTests"/>: an evaluation that wrongly calls the read entry.</summary>
internal static class EvaluationThatCallsTheOntologyReadGate
{
    internal static bool Judge(PolicyVersionValidator gate, PolicyVersionSnapshot pv) => gate.TryPrepareForRead(pv, out _);
}

/// <summary>
/// Must-fire fixture for <see cref="BillingGateForReadCallerGuardTests"/>: an "evaluation" outside the read models (here the ArchTests namespace,
/// standing in for Services/Signals) that wrongly calls the read entry.
/// </summary>
internal static class EvaluationThatCallsTheReadGate
{
    internal static bool Judge(PolicyVersionValidator gate, PolicyVersionSnapshot pv) => gate.TryPrepareBillingRuleForRead(pv, out _);
}
