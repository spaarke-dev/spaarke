using System.Reflection;
using System.Reflection.Emit;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1: this build reads plan content that the next build writes, and writes none of it: the diagnostic kinds
/// <c>ScopeOff</c>, <c>Abandoned</c>, <c>SeriesComplete</c>, <c>OutsideRuleRange</c>, <c>RuleNotMatched</c>, <c>ReinstatementNotTrusted</c> and
/// <c>ReinstatementDesignItems</c>, and the members
/// <see cref="CreateTaskIntent.ClosedOutcome"/>, <see cref="CreateTaskIntent.Alternative"/> and <see cref="RaiseRenewalIntent.StandingDecision"/>.
/// A reader ships one build before its writer (<see cref="PlanJson"/>), so a rollback of the writers' build always lands on a build that reads
/// its plans. The change that brings a writer removes its entries here, and the guard with the last of them.
/// </summary>
/// <remarks>
/// <para><b>Why IL.</b> An object initializer and a <c>with</c> expression both call the property's <c>init</c> accessor, so
/// <see cref="IlCallScan"/> sees every way code sets one. Reading a stored plan sets them by reflection and is not seen. A diagnostic's kind must be
/// a constant where it is set: a value that is passed in or chosen there could be any kind, so it fires too.</para>
/// <para><b>Scope.</b> The engine and the BFF, the two assemblies that build plans. The rules tools only read them.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>PlanContentControl*</c> fixtures.</para>
/// </remarks>
public class UnwrittenPlanContentGuardTests
{
    private static readonly PlanDiagnosticKind[] ReadOnlyKinds =
    [
        PlanDiagnosticKind.ScopeOff, PlanDiagnosticKind.Abandoned, PlanDiagnosticKind.SeriesComplete, PlanDiagnosticKind.OutsideRuleRange,
        PlanDiagnosticKind.RuleNotMatched, PlanDiagnosticKind.ReinstatementNotTrusted, PlanDiagnosticKind.ReinstatementDesignItems,
    ];

    private static readonly MethodInfo SetKind = Setter(typeof(PlanDiagnostic), nameof(PlanDiagnostic.Kind));

    private static readonly MethodInfo[] SetMembers =
    [
        Setter(typeof(CreateTaskIntent), nameof(CreateTaskIntent.ClosedOutcome)), Setter(typeof(CreateTaskIntent), nameof(CreateTaskIntent.Alternative)),
        Setter(typeof(RaiseRenewalIntent), nameof(RaiseRenewalIntent.StandingDecision)),
    ];

    [Fact(DisplayName = "No production code writes the plan content that only the next build writes")]
    public void NothingWritesThePlanContentOfTheNextBuild()
    {
        var types = typeof(OutcomePlan).Assembly.GetTypes().Concat(typeof(Program).Assembly.GetTypes()).ToList();
        var (written, kindsSet) = Scan(types);

        Assert.True(written.Count == 0,
            "This build reads the diagnostic kinds " + string.Join(", ", ReadOnlyKinds) + ", CreateTaskIntent.ClosedOutcome/Alternative and " +
            "RaiseRenewalIntent.StandingDecision, and must not write them: a reader ships one build before its writer (PlanJson remarks). The change that " +
            "brings a writer (tasks 405c, 405k, 405f and 405d) removes its entries here; the writers of 405c also remove the execution check " +
            "PlanExecutor.NeedsNewerBuild. Written by:\n" + string.Join("\n", written));

        // The guard is armed: it finds the evaluator setting each kind this build does write.
        Assert.Equal(Enum.GetValues<PlanDiagnosticKind>().Except(ReadOnlyKinds).Order(), kindsSet.Distinct().Order());
    }

    [Fact(DisplayName = "Controls: each kind and member fires, also in a with expression, a lambda, a choice and a passed value; the other kinds, a read and a name do not")]
    public void Detector_MustFireAndMustNotFire()
    {
        string[] fires =
        [
            nameof(PlanContentControlWrites.ScopeOff), nameof(PlanContentControlWrites.Abandoned), nameof(PlanContentControlWrites.SeriesComplete),
            nameof(PlanContentControlWrites.OutsideRuleRange), nameof(PlanContentControlWrites.RuleNotMatched), nameof(PlanContentControlWrites.Chosen),
            nameof(PlanContentControlWrites.Passed), nameof(PlanContentControlWrites.Closed), nameof(PlanContentControlWrites.Alternative),
            nameof(PlanContentControlWrites.Standing), nameof(PlanContentControlWrites.ReinstatementNotTrusted),
            nameof(PlanContentControlWrites.ReinstatementDesignItems),
        ];
        var written = Scan(IlCallScan.WithNested(typeof(PlanContentControlWrites))).Written;

        Assert.All(fires, method => Assert.Contains(written, w => w.Contains("." + method + " ", StringComparison.Ordinal)));
        Assert.Contains(written, w => w.Contains(nameof(PlanContentControlWrites.InALambda), StringComparison.Ordinal));
        Assert.Equal(fires.Length + 1, written.Count);

        Assert.Empty(Scan(IlCallScan.WithNested(typeof(PlanContentControlReads))).Written);
    }

    /// <summary>What <paramref name="types"/> write of the guarded content, and every constant kind they set.</summary>
    private static (List<string> Written, List<PlanDiagnosticKind> KindsSet) Scan(IEnumerable<Type> types)
    {
        var written = new List<string>();
        var kindsSet = new List<PlanDiagnosticKind>();
        foreach (var method in types.SelectMany(IlCallScan.DeclaredBodies))
        {
            var called = IlCallScan.ReferencedMethods(method).ToList();
            written.AddRange(SetMembers.Where(m => called.Any(c => Same(c, m))).Select(m => $"{IlCallScan.Describe(method)} sets {m.Name}"));
            if (!called.Any(c => Same(c, SetKind)))
                continue;

            var body = IlCallScan.Instructions(method);
            var targets = body.Where(i => i.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch)
                .SelectMany(i => i.Targets ?? [i.Operand]).ToHashSet();
            for (var n = 0; n < body.Count; n++)
            {
                if (body[n].OpCode.OperandType != OperandType.InlineMethod
                    || !Same(method.Module.ResolveMethod(body[n].Operand, method.DeclaringType!.IsGenericType ? method.DeclaringType.GetGenericArguments() : null,
                        method.IsGenericMethod ? method.GetGenericArguments() : null)!, SetKind))
                {
                    continue;
                }

                // A constant is loaded just before the call, and no branch joins between the two (a ?: does).
                var kind = n > 0 && !targets.Contains(body[n].Offset) ? Constant(body[n - 1]) : null;
                if (kind is { } known)
                    kindsSet.Add(known);
                if (kind is null || ReadOnlyKinds.Contains(kind.Value))
                    written.Add($"{IlCallScan.Describe(method)} sets Kind to {kind?.ToString() ?? "a value that is not a constant"}");
            }
        }

        return (written, kindsSet);
    }

    private static PlanDiagnosticKind? Constant(IlCallScan.IlInstruction instruction)
    {
        var code = instruction.OpCode;
        if (code == OpCodes.Ldc_I4_S || code == OpCodes.Ldc_I4)
            return (PlanDiagnosticKind)instruction.Operand;
        return code.Value >= OpCodes.Ldc_I4_0.Value && code.Value <= OpCodes.Ldc_I4_8.Value
            ? (PlanDiagnosticKind)(code.Value - OpCodes.Ldc_I4_0.Value)
            : null;
    }

    private static MethodInfo Setter(Type type, string property) => type.GetProperty(property)!.SetMethod!;

    private static bool Same(MethodBase called, MethodInfo setter) => called.HasSameMetadataDefinitionAs(setter);
}

// Compiled control fixtures for UnwrittenPlanContentGuardTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: every method writes one guarded kind or member.</summary>
internal static class PlanContentControlWrites
{
    internal static PlanDiagnostic ScopeOff() => new() { Kind = PlanDiagnosticKind.ScopeOff, Message = "m", MissingFacts = [] };

    internal static PlanDiagnostic Abandoned() => new() { Kind = PlanDiagnosticKind.Abandoned, Message = "m", MissingFacts = [] };

    internal static PlanDiagnostic SeriesComplete() => new() { Kind = PlanDiagnosticKind.SeriesComplete, Message = "m", MissingFacts = [] };

    internal static PlanDiagnostic OutsideRuleRange() => new() { Kind = PlanDiagnosticKind.OutsideRuleRange, Message = "m", MissingFacts = [] };

    internal static PlanDiagnostic RuleNotMatched(PlanDiagnostic other) => other with { Kind = PlanDiagnosticKind.RuleNotMatched };

    internal static PlanDiagnostic ReinstatementNotTrusted() => new() { Kind = PlanDiagnosticKind.ReinstatementNotTrusted, Message = "m", MissingFacts = [] };

    internal static PlanDiagnostic ReinstatementDesignItems() => new() { Kind = PlanDiagnosticKind.ReinstatementDesignItems, Message = "m", MissingFacts = [] };

    internal static PlanDiagnostic Chosen(bool off, PlanDiagnostic other) =>
        other with { Kind = off ? PlanDiagnosticKind.ScopeOff : PlanDiagnosticKind.NotStarted };

    internal static PlanDiagnostic Passed(PlanDiagnosticKind kind, PlanDiagnostic other) => other with { Kind = kind };

    internal static CreateTaskIntent Closed(CreateTaskIntent task) => task with { ClosedOutcome = ContentCompletionOutcome.Abandoned };

    internal static CreateTaskIntent Alternative(CreateTaskIntent task) => task with { Alternative = PlanAlternative.OpenTasks };

    internal static RaiseRenewalIntent Standing(RaiseRenewalIntent renewal) => renewal with { StandingDecision = RenewalStandingDecision.None };

    internal static Func<CreateTaskIntent, CreateTaskIntent> InALambda() => task => task with { Alternative = PlanAlternative.DoNotPayRecord };
}

/// <summary>MUST NOT FIRE: a kind this build writes, reading and comparing the guarded content, and naming it.</summary>
internal static class PlanContentControlReads
{
    internal static PlanDiagnostic NotStarted() => new() { Kind = PlanDiagnosticKind.NotStarted, Message = "m", MissingFacts = [] };

    internal static bool Compared(PlanDiagnostic diagnostic, CreateTaskIntent task) =>
        diagnostic.Kind is PlanDiagnosticKind.ScopeOff or PlanDiagnosticKind.Abandoned && task.ClosedOutcome is null && task.Alternative is PlanAlternative.OpenTasks;

    internal static string Named() => nameof(CreateTaskIntent.ClosedOutcome) + nameof(PlanDiagnosticKind.ScopeOff);

    internal static CreateTaskIntent OtherMember(CreateTaskIntent task) => task with { Reminders = null };

    internal static bool StandingRead(RaiseRenewalIntent renewal) => renewal.StandingDecision is RenewalStandingDecision.None;

    internal static RaiseRenewalIntent OtherRenewalMember(RaiseRenewalIntent renewal) => renewal with { GraceEnd = null };
}
