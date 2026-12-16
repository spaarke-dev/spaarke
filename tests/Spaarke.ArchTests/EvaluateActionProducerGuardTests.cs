using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 411c S2 (uac-r2 pass 1 F2 of ruling A, pass 2 F3, 2026-12-15): <c>EvaluateActionJobHandler</c> reads a person's
/// Action's <c>sprk_regardingipright</c> app-only, so a job it runs is exactly as trusted as whoever enqueued it. The one producer is
/// <see cref="CompletionActionEnqueuer"/> (a completed engine Task's own, trusted-run right); its settings gate (<c>RightSource</c>, default
/// <c>NoActionRightSource</c>) is what keeps a person's Action from reaching it today. This pin makes "the only producer" a fact the build checks,
/// read from the COMPILED IL (<see cref="IlCallScan"/>), so a target-typed <c>new(...)</c>, an aliased method group and a hand-built
/// <see cref="JobContract"/> are all seen: outside <see cref="EvaluateActionJobHandler"/>, its payload record and the enqueuer, no BFF method
/// references (1) <c>EvaluateActionJobHandler.CreateJob</c> (call or method group), (2) the <see cref="EvaluateActionPayload"/> constructor, or (3)
/// loads the string <c>"rules.evaluate"</c> (the job type, whether written out or folded from <c>JobTypeName</c>).
/// <para>A FUTURE producer for a person's Action (an endpoint, an intake, a tool) MUST check the person's right as the user
/// (<c>CallerRecordAccessProbe</c>) before it enqueues, and is added to <see cref="Producers"/> in the same change, with that check tested
/// (known limit K, notes/task-411-miss-sweep.md "411c R3 S2 pass-1 fixes"). Not visible to a scan: a payload deserialized from JSON by the
/// runtime, or a job type assembled at run time from pieces.</para>
/// Enforced by: this IL scan (CI and the Stop hook), with a must-fire control per form and must-not-fire controls.
/// </summary>
public sealed class EvaluateActionProducerGuardTests
{
    /// <summary>The handler (with its partial parts and nested types), its payload record, and the one producer.</summary>
    private static readonly Type[] Producers = [typeof(EvaluateActionJobHandler), typeof(EvaluateActionPayload), typeof(CompletionActionEnqueuer)];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    /// <summary>The outermost types (not in <see cref="Producers"/>) that create an evaluate-action job or its payload, by form.</summary>
    private static (Type Type, string Form)[] ProducersOutside(IEnumerable<Type> types)
    {
        var all = types.ToArray();
        var references = IlCallScan.MethodReferences(all)
            .Where(r => (r.Target.DeclaringType == typeof(EvaluateActionJobHandler) && r.Target.Name == nameof(EvaluateActionJobHandler.CreateJob))
                        || (r.Target.DeclaringType == typeof(EvaluateActionPayload) && r.Target.Name == ".ctor"
                            && !r.Target.GetParameters().Any(p => p.ParameterType == typeof(EvaluateActionPayload)))) // not the record's synthesized copy constructor
            .Select(r => (Type: IlCallScan.Outermost(r.Caller), Form: r.Target.Name == ".ctor" ? "payload constructor" : "CreateJob"));
        var jobTypeLoads = IlCallScan.StringLoads(all)
            .Where(s => s.Value == EvaluateActionJobHandler.JobTypeName)
            .Select(s => (Type: IlCallScan.Outermost(s.Caller), Form: "job type string"));

        return references.Concat(jobTypeLoads)
            .Where(f => !Producers.Contains(f.Type))
            .Distinct()
            .OrderBy(f => f.Type.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    [Fact(DisplayName = "411c S2 ruling A: only CompletionActionEnqueuer produces an evaluate-action job (a person's Action is never enqueued without a user right check)")]
    public void OnlyTheCompletionActionEnqueuer_ProducesEvaluateActionJobs()
    {
        var outside = ProducersOutside(BffTypes.Value);
        Assert.True(outside.Length == 0,
            "EvaluateActionJobHandler reads sprk_regardingipright app-only: a new producer must first check the right as the user " +
            "(CallerRecordAccessProbe), then be added to Producers here with that check tested. Produced by:\n" +
            string.Join("\n", outside.Select(o => $"{o.Type.FullName} ({o.Form})")));

        // Armed, and not stale: the one producer is found creating the job and the payload.
        var enqueuer = IlCallScan.WithNested(typeof(CompletionActionEnqueuer)).ToArray();
        Assert.Contains(IlCallScan.MethodReferences(enqueuer), r => r.Target.DeclaringType == typeof(EvaluateActionJobHandler) && r.Target.Name == nameof(EvaluateActionJobHandler.CreateJob));
        Assert.Contains(IlCallScan.MethodReferences(enqueuer), r => r.Target.DeclaringType == typeof(EvaluateActionPayload) && r.Target.Name == ".ctor");
        Assert.Contains(IlCallScan.StringLoads(IlCallScan.WithNested(typeof(EvaluateActionJobHandler))), s => s.Value == EvaluateActionJobHandler.JobTypeName);
    }

    [Fact(DisplayName = "411c S2 ruling A controls: each form of producing the job fires (CreateJob, aliased method group, target-typed payload, hand-built JobContract, literal job type); naming one does not")]
    public void TheProducerScan_MustFireAndMustNotFire()
    {
        (Type Control, string Form)[] fire =
        [
            (typeof(EvaluateProducerControlCreateJob), "CreateJob"),
            (typeof(EvaluateProducerControlAliasedCreateJob), "CreateJob"),
            (typeof(EvaluateProducerControlTargetTypedPayload), "payload constructor"),
            (typeof(EvaluateProducerControlHandBuiltJob), "job type string"),
            (typeof(EvaluateProducerControlLiteralJobType), "job type string"),
        ];
        foreach (var (control, form) in fire)
            Assert.Contains(ProducersOutside(IlCallScan.WithNested(control)), f => f.Type == control && f.Form == form);

        // Must not fire: a name only (nameof), another handler's CreateJob, the payload type named but never built.
        foreach (var quiet in new[] { typeof(EvaluateProducerControlNameOnly), typeof(EvaluateProducerControlOtherJob) })
            Assert.Empty(ProducersOutside(IlCallScan.WithNested(quiet)));
        Assert.DoesNotContain(typeof(EvaluateProducerControlCreateJob), Producers);
    }
}

/// <summary>MUST FIRE: the plain call.</summary>
internal static class EvaluateProducerControlCreateJob
{
    internal static JobContract Run(Guid action, Guid right) => EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(action, right), "c");
}

/// <summary>MUST FIRE: a method group aliased to a delegate, called later.</summary>
internal static class EvaluateProducerControlAliasedCreateJob
{
    internal static JobContract Run(EvaluateActionPayload payload)
    {
        Func<EvaluateActionPayload, string, JobContract> make = EvaluateActionJobHandler.CreateJob;
        return make(payload, "c");
    }
}

/// <summary>MUST FIRE: a target-typed <c>new(...)</c> payload (a text scan for the type name misses it).</summary>
internal static class EvaluateProducerControlTargetTypedPayload
{
    internal static EvaluateActionPayload Run(Guid action, Guid right)
    {
        EvaluateActionPayload payload = new(action, right);
        return payload;
    }
}

/// <summary>MUST FIRE: a job built by hand with the handler's job type constant.</summary>
internal static class EvaluateProducerControlHandBuiltJob
{
    internal static JobContract Run() => new() { JobType = EvaluateActionJobHandler.JobTypeName, SubjectId = "x" };
}

/// <summary>MUST FIRE: a job built by hand with the job type written out.</summary>
internal static class EvaluateProducerControlLiteralJobType
{
    internal static JobContract Run() => new() { JobType = "rules.evaluate", SubjectId = "x" };
}

/// <summary>MUST NOT FIRE: names the handler and the payload without producing anything.</summary>
internal static class EvaluateProducerControlNameOnly
{
    internal static string Run(EvaluateActionPayload? payload) => nameof(EvaluateActionJobHandler.CreateJob) + (payload?.ActionEventId.ToString() ?? "");
}

/// <summary>MUST NOT FIRE: another handler's <c>CreateJob</c>.</summary>
internal static class EvaluateProducerControlOtherJob
{
    internal static JobContract Run() => Sprk.Bff.Api.Services.Rules.Recalculation.RecalculationJobHandler.CreateJob(new(Guid.Empty), "c");
}
