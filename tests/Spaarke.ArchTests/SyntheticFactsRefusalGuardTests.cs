using System.Reflection;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1, uac-r2 pre-master ruling (2026-12-13): a plan evaluated over the development-only synthetic IP portfolio
/// (<c>FactSource.Synthetic</c>) is never applied by a person. Two paths could apply one, and each refuses it before it writes anything:
/// <list type="bullet">
/// <item>the interactive commit (<see cref="InteractiveRulesService.CommitAsync"/>) asks the evaluation's <c>SyntheticFacts</c> and answers
/// <see cref="InteractiveCodes.SyntheticFacts"/> before <c>RecordAndExecuteAsync</c> (its only writer: the run row, then the executor);</item>
/// <item>the closure confirm (<c>ClosureService.ConfirmCoreAsync</c>), which reads no facts, asks <see cref="ClosureService.RunFactSourceRefusal"/>
/// over the fact source its run recorded, before <see cref="RunRecorder.BeginConfirmationAsync"/> (its first write); that check answers
/// <see cref="ClosureCodes.SyntheticFacts"/> for <c>Synthetic</c> and <see cref="ClosureCodes.FactSourceUnknown"/> for anything else it does not know
/// (fail closed).</item>
/// </list>
/// </summary>
/// <remarks>
/// <para><b>What is pinned (IL).</b> <see cref="IlCallScan"/> reads the compiled body (an async method's <c>MoveNext</c>): the check is referenced,
/// in IL order before the write, and the refusal code is loaded. A comment, a string in another method or a <c>nameof</c> does not count. The unit
/// tests (<c>InteractiveRulesServiceTests</c>, <c>ClosureConfirmServiceTests</c>) prove the behaviour; this guard keeps the checks from being
/// removed or moved after the write.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>SyntheticGuardControl*</c> fixtures:
/// a check before the write passes; no check, a check after the write, or no refusal code fires. Enforced by: this guard (ArchTests in CI and the
/// Stop hook).</para>
/// </remarks>
public class SyntheticFactsRefusalGuardTests
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static MethodInfo Method(Type type, string name) =>
        type.GetMethods(All).SingleOrDefault(m => m.Name == name)
        ?? throw new InvalidOperationException($"{type.FullName}.{name} is missing.");

    private static MethodInfo Getter(Type type, string property) =>
        type.GetProperty(property, All)?.GetMethod ?? throw new InvalidOperationException($"{type.FullName}.{property} is missing.");

    [Fact(DisplayName = "uac-r2 pre-master: the interactive commit asks SyntheticFacts and refuses with synthetic_facts BEFORE its only writer")]
    public void TheInteractiveCommit_RefusesSyntheticFacts_BeforeItWrites()
    {
        var evaluated = typeof(InteractiveRulesService).GetNestedType("Evaluated", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("InteractiveRulesService.Evaluated is missing.");

        var problems = Problems(
            Method(typeof(InteractiveRulesService), nameof(InteractiveRulesService.CommitAsync)),
            check: Getter(evaluated, "SyntheticFacts"),
            write: Method(typeof(InteractiveRulesService), "RecordAndExecuteAsync"),
            codes: [InteractiveCodes.SyntheticFacts]);

        Assert.True(problems.Count == 0, "InteractiveRulesService.CommitAsync must refuse a synthetic plan before it records or executes anything:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "uac-r2 pre-master: the closure confirm asks RunFactSourceRefusal on its run's recorded source BEFORE its first write")]
    public void TheClosureConfirm_RefusesASyntheticRun_BeforeItWrites()
    {
        var problems = Problems(
            Method(typeof(ClosureService), "ConfirmCoreAsync"),
            check: Method(typeof(ClosureService), nameof(ClosureService.RunFactSourceRefusal)),
            write: Method(typeof(RunRecorder), nameof(RunRecorder.BeginConfirmationAsync)),
            codes: []);

        Assert.True(problems.Count == 0, "ClosureService.ConfirmCoreAsync must refuse a run whose recorded fact source is Synthetic (or unknown) before it writes:\n"
            + string.Join("\n", problems));
    }

    [Fact(DisplayName = "uac-r2 pre-master: the confirm's fact-source check names Synthetic and answers synthetic_facts and fact_source_unknown")]
    public void TheConfirmFactSourceCheck_LoadsItsCodes()
    {
        var loads = Loads(Method(typeof(ClosureService), nameof(ClosureService.RunFactSourceRefusal)));

        Assert.Contains("Synthetic", loads);
        Assert.Contains(ClosureCodes.SyntheticFacts, loads);
        Assert.Contains(ClosureCodes.FactSourceUnknown, loads);
    }

    [Fact(DisplayName = "uac-r2 pre-master guard controls: a check before the write passes; no check, a check after the write, or no refusal code fires")]
    public void Detector_MustFireAndMustNotFire()
    {
        var check = Getter(typeof(SyntheticGuardControlEvaluation), nameof(SyntheticGuardControlEvaluation.SyntheticFacts));
        var write = Method(typeof(SyntheticGuardControlEvaluation), nameof(SyntheticGuardControlEvaluation.WriteAsync));
        string[] codes = [InteractiveCodes.SyntheticFacts];

        Assert.Empty(Problems(Method(typeof(SyntheticGuardControlChecksFirst), "CommitAsync"), check, write, codes));
        foreach (var type in new[] { typeof(SyntheticGuardControlNoCheck), typeof(SyntheticGuardControlChecksAfterWrite), typeof(SyntheticGuardControlNoCode), typeof(SyntheticGuardControlNameOnly) })
            Assert.True(Problems(Method(type, "CommitAsync"), check, write, codes).Count > 0, type.Name + " must fire");
    }

    /// <summary>What is wrong with <paramref name="source"/>: the check missing, the write missing (the guard is not armed), the check after the write, a code not loaded.</summary>
    private static List<string> Problems(MethodInfo source, MethodInfo check, MethodInfo write, string[] codes)
    {
        var body = IlCallScan.CompiledBody(source);
        var references = IlCallScan.ReferencedMethods(body).ToList();
        var checkAt = references.FindIndex(r => r.HasSameMetadataDefinitionAs(check));
        var writeAt = references.FindIndex(r => r.HasSameMetadataDefinitionAs(write));
        var problems = new List<string>();
        if (checkAt < 0)
            problems.Add($"{IlCallScan.Describe(source)} does not reference {IlCallScan.Describe(check)}.");
        if (writeAt < 0)
            problems.Add($"{IlCallScan.Describe(source)} does not reference {IlCallScan.Describe(write)} (the guard is not armed).");
        if (checkAt >= 0 && writeAt >= 0 && checkAt > writeAt)
            problems.Add($"{IlCallScan.Describe(source)} references {IlCallScan.Describe(check)} only after {IlCallScan.Describe(write)}.");

        var loads = Loads(source);
        problems.AddRange(codes.Where(code => !loads.Contains(code)).Select(code => $"{IlCallScan.Describe(source)} does not answer {code}."));
        return problems;
    }

    /// <summary>The string constants the compiled body of <paramref name="source"/> loads.</summary>
    private static HashSet<string> Loads(MethodInfo source)
    {
        var body = IlCallScan.CompiledBody(source);
        return IlCallScan.StringLoads([body.DeclaringType!]).Where(l => l.CallerMethod == body).Select(l => l.Value).ToHashSet(StringComparer.Ordinal);
    }
}

// Compiled control fixtures for SyntheticFactsRefusalGuardTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>The evaluation and the writer the controls use.</summary>
internal sealed class SyntheticGuardControlEvaluation
{
    internal bool SyntheticFacts { get; init; }

    internal Task WriteAsync() => Task.CompletedTask;
}

/// <summary>MUST NOT FIRE: the check and its refusal code, then the write.</summary>
internal static class SyntheticGuardControlChecksFirst
{
    internal static async Task<string?> CommitAsync(SyntheticGuardControlEvaluation evaluation)
    {
        await Task.Yield();
        if (evaluation.SyntheticFacts)
            return InteractiveCodes.SyntheticFacts;
        await evaluation.WriteAsync();
        return null;
    }
}

/// <summary>MUST FIRE: no check at all.</summary>
internal static class SyntheticGuardControlNoCheck
{
    internal static async Task<string?> CommitAsync(SyntheticGuardControlEvaluation evaluation)
    {
        await Task.Yield();
        await evaluation.WriteAsync();
        return null;
    }
}

/// <summary>MUST FIRE: the check comes after the write.</summary>
internal static class SyntheticGuardControlChecksAfterWrite
{
    internal static async Task<string?> CommitAsync(SyntheticGuardControlEvaluation evaluation)
    {
        await evaluation.WriteAsync();
        return evaluation.SyntheticFacts ? InteractiveCodes.SyntheticFacts : null;
    }
}

/// <summary>MUST FIRE: the check is asked but the refusal is not the coded one.</summary>
internal static class SyntheticGuardControlNoCode
{
    internal static async Task<string?> CommitAsync(SyntheticGuardControlEvaluation evaluation)
    {
        await Task.Yield();
        if (evaluation.SyntheticFacts)
            return null;
        await evaluation.WriteAsync();
        return null;
    }
}

/// <summary>MUST FIRE: only names the check and the code.</summary>
internal static class SyntheticGuardControlNameOnly
{
    internal static async Task<string?> CommitAsync(SyntheticGuardControlEvaluation evaluation)
    {
        await evaluation.WriteAsync();
        return nameof(SyntheticGuardControlEvaluation.SyntheticFacts) + nameof(InteractiveCodes.SyntheticFacts);
    }
}
