using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 411c S2 (uac-r2 pass 1 F2 of ruling A, pass 2 F3, 2026-12-15): <c>EvaluateActionJobHandler</c> reads a person's
/// Action's <c>sprk_regardingipright</c> app-only, so a job it runs is exactly as trusted as whoever enqueued it. The one producer is
/// <see cref="CompletionActionEnqueuer"/> (a completed engine Task's own K3-checked right, onto an Action it creates itself), so a person's Action never
/// reaches the job through it: a close confirms the Task's right first (<c>ClosureRight</c>, task 408b B1). This pin makes "the only producer" a fact the build checks,
/// read from the COMPILED IL (<see cref="IlCallScan"/>), so a target-typed <c>new(...)</c>, an aliased method group and a hand-built
/// <see cref="JobContract"/> are all seen: outside <see cref="EvaluateActionJobHandler"/>, its payload record and the enqueuer, no BFF method
/// references (1) <c>EvaluateActionJobHandler.CreateJob</c> (call or method group), (2) the <see cref="EvaluateActionPayload"/> constructor, or (3)
/// loads the string <c>"rules.evaluate"</c> (the job type, whether written out or folded from <c>JobTypeName</c>).
/// <para>A FUTURE producer for a person's Action (an endpoint, an intake, a tool) MUST check the person's right as the user
/// (<c>CallerRecordAccessProbe</c>) before it enqueues, and is added to <see cref="Producers"/> in the same change, with that check tested
/// (known limit K, notes/task-411-miss-sweep.md "411c R3 S2 pass-1 fixes"). Not visible to a scan: a payload deserialized from JSON by the
/// runtime, or a job type assembled at run time from pieces.</para>
/// <para>Task 411c-2: the enqueuer's TaskMissed path (<see cref="CompletionActionEnqueuer.RecordMissAsync"/>) is the same producer, about the
/// missed Task's own K3-checked <c>sprk_engineright</c>; it is called by the miss sweep only (<see cref="MissSweepService"/>), pinned below, so a
/// second caller cannot record a TaskMissed Action for a Task the sweep did not decide is missed.</para>
/// <para>Task 405b part 2: its renewal period path (<see cref="CompletionActionEnqueuer.RecordPeriodAsync"/>) is the same producer, about a period no
/// Task was closed for. It does not read the renewals switch itself, so its callers are pinned to the two classes that do:
/// <see cref="IpRenewalCompletionIntake"/> and <see cref="RaiseRenewalHandler"/>.</para>
/// <para>Task 412: <see cref="IpActionEntry"/> is the second producer, for the IP module's creating Action (an app-created, unstamped Action that
/// the evaluate job reads as a person's, on its <c>sprk_regardingipright</c>). It satisfies the rule above by contract, not by a check of its
/// own: IP checks AppendTo on the right as the acting user before it writes the Action (uac-r2 ruling 1, the only gate), and the entry point
/// re-reads the Action and its right app-only before it enqueues. Its callers are pinned in turn (<c>IpActionEntryCallerGuardTests</c>: an
/// allow-list, empty until IP task 062 adds its gateway with uac-r2's review), so the user check stays in front of every raise.</para>
/// <para>Task 500b: <see cref="CandidateActionRecorder"/> is the third producer, for the Action of a docket candidate a person confirmed. The check as the user is
/// made before the confirmation is stored: <c>CandidateDispositions</c> asks <c>ICandidateAccess.CanCallerRecordAsync</c>, which is the ordinary create's check on
/// the candidate's right (<c>CallerRecordAccessProbe</c>, by <c>CandidateAuthorization.DecideRecordAsync</c>), on confirm, on correct and on finishing one. The
/// recorder records only a stored confirmation that names its person, and creates the Action itself. Tested in <c>CandidateDispositionsTests</c> and
/// <c>CandidateAccessAuthTests</c>. The recorder is reached only through the dispositions, pinned below.</para>
/// <para>Task 408b-2: a person can leave out Tasks when an Action is recorded, and the first run of that Action has to find the choice. So each submit of a producer keeps the choice first, or
/// <see cref="NoChoice"/> says why there can be none; a new producer does one of the two.</para>
/// <para>Task 405o: <see cref="RenewalCheckStarter"/>, of the daily renewal check, is the fourth producer. No person is behind it and it records no Action: it starts the evaluation of an Action
/// that is there, and only of one this application sealed for the right that is checked, or of IP's own Action at the id computed from that right (<c>RenewalStartActions</c>); a person's Action
/// is never one of them. Directly before each submit it reads the right, the Action, its runs and the stored choices again and decides again. Tested in <c>RenewalStartActionsTests</c> and
/// <c>RenewalCheckStarterTests</c>. It is also the one caller of the factory of a check pass, whose pass key is reserved (<see cref="EvaluateActionJobHandler.CreateCheckPassJob"/>), and the
/// sweep is the one caller of the starter; both are pinned below, each with what is asked first.</para>
/// Enforced by: this IL scan (CI and the Stop hook), with a must-fire control per form and must-not-fire controls.
/// </summary>
public sealed class EvaluateActionProducerGuardTests
{
    /// <summary>The methods that submit an evaluation without keeping a choice first, each with why the Action can have none.</summary>
    private static readonly IReadOnlyDictionary<string, string> NoChoice = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["CompletionActionEnqueuer.RecordMissAsync"] = "The Action of a passed date: no person records it, so nobody can leave anything out.",
        ["RenewalCheckStarter.Work.JobOf"] = "An Action that is there already. The decision before each submit asks for a choice whose row is still to come (RunRecorder.CloseChoiceToComeAsync), and nothing is started while there is one.",
        ["IpActionEntry.RaiseAsync"] = "IP's own Action. An engine row (EvaluateActionJobHandler.ClaimsEngine) is refused there, so it never submits a completion Action or a candidate's whose choice is still to come.",
    };

    /// <summary>The methods of <paramref name="types"/> that submit an evaluation of an Action and do not call <c>KeepChoiceAsync</c> before it.</summary>
    private static string[] SubmitsWithoutAChoice(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .GroupBy(r => (r.Caller, r.CallerMethod))
            .Where(body => body.Any(r => r.Target.DeclaringType == typeof(EvaluateActionJobHandler) && r.Target.Name == nameof(EvaluateActionJobHandler.CreateJob)))
            .Where(body => !body.TakeWhile(r => r.Target.Name != nameof(JobSubmissionService.SubmitJobAsync)).Any(r => r.Target.Name == "KeepChoiceAsync"))
            .Select(body => $"{IlCallScan.Outermost(body.Key.Caller).Name}.{IlCallScan.SourceMethodName(body.Key.Caller, body.Key.CallerMethod)}")
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "408b-2: every submit of an Action's evaluation keeps what a person left out first, or is listed with why there can be nothing")]
    public void EverySubmit_KeepsTheChoiceFirst()
    {
        var found = SubmitsWithoutAChoice(BffTypes.Value.Where(t => IlCallScan.Outermost(t) != typeof(EvaluateActionJobHandler)));
        Assert.True(found.SequenceEqual(NoChoice.Keys, StringComparer.Ordinal),
            "An evaluation that starts before the choice row is there creates the Tasks a person left out. Keep the choice before SubmitJobAsync, or list the method in NoChoice with why there can be none. Found:\n"
            + string.Join("\n", found));
        Assert.Contains(IlCallScan.MethodReferences(IlCallScan.WithNested(typeof(IpActionEntry))),
            r => r.Target.DeclaringType == typeof(EvaluateActionJobHandler) && r.Target.Name == nameof(EvaluateActionJobHandler.ClaimsEngine));
        Assert.Contains(IlCallScan.MethodReferences(IlCallScan.WithNested(typeof(RenewalStartActions))),
            r => r.Target.DeclaringType == typeof(RunRecorder) && r.Target.Name == nameof(RunRecorder.CloseChoiceToComeAsync));
    }

    [Fact(DisplayName = "408b-2 controls: a submit without the choice, and one before it, fire; one after it does not")]
    public void TheChoiceScan_MustFireAndMustNotFire()
    {
        foreach (var control in new[] { typeof(ChoiceControlNone), typeof(ChoiceControlAfter) })
            Assert.Equal(new[] { $"{control.Name}.Run" }, SubmitsWithoutAChoice(IlCallScan.WithNested(control)));
        Assert.Empty(SubmitsWithoutAChoice(IlCallScan.WithNested(typeof(ChoiceControlBefore))));
    }

    /// <summary>The handler (with its partial parts and nested types), its payload record, and the four producers (task 412: the IP entry point; task 500b: the recorder of a docket candidate's Action; task 405o: the starter of the renewal check).</summary>
    private static readonly Type[] Producers =
        [typeof(EvaluateActionJobHandler), typeof(EvaluateActionPayload), typeof(CompletionActionEnqueuer), typeof(IpActionEntry), typeof(CandidateActionRecorder), typeof(RenewalCheckStarter)];

    /// <summary>The types of the BFF and of the library <c>Spaarke.Rules.Data</c>, which runs in it.</summary>
    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => [.. typeof(Program).Assembly.GetTypes(), .. RulesDataLibrary.Types]);

    [Fact(DisplayName = "414c control: the scan reads the library Spaarke.Rules.Data too")]
    public void TheLibrary_IsScanned() => Assert.Contains(typeof(IpRenewalHistorySource), BffTypes.Value);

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

    [Fact(DisplayName = "411c S2 ruling A, 412, 500b, 405o: only CompletionActionEnqueuer, IpActionEntry, CandidateActionRecorder and RenewalCheckStarter produce an evaluate-action job (a person's Action is never enqueued without a user right check)")]
    public void OnlyTheKnownProducers_ProduceEvaluateActionJobs()
    {
        var outside = ProducersOutside(BffTypes.Value);
        Assert.True(outside.Length == 0,
            "EvaluateActionJobHandler reads sprk_regardingipright app-only: a new producer must first check the right as the user " +
            "(CallerRecordAccessProbe), then be added to Producers here with that check tested. Produced by:\n" +
            string.Join("\n", outside.Select(o => $"{o.Type.FullName} ({o.Form})")));

        // Armed, and not stale: each producer is found creating the job and the payload.
        foreach (var producer in new[] { typeof(CompletionActionEnqueuer), typeof(IpActionEntry), typeof(CandidateActionRecorder), typeof(RenewalCheckStarter) })
        {
            var types = IlCallScan.WithNested(producer).ToArray();
            Assert.Contains(IlCallScan.MethodReferences(types), r => r.Target.DeclaringType == typeof(EvaluateActionJobHandler) && r.Target.Name == nameof(EvaluateActionJobHandler.CreateJob));
            Assert.Contains(IlCallScan.MethodReferences(types), r => r.Target.DeclaringType == typeof(EvaluateActionPayload) && r.Target.Name == ".ctor");
        }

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

    /// <summary>The outermost types that call <see cref="ICandidateActionRecorder.RecordAsync"/>, by the seam or by the recorder.</summary>
    private static Type[] CandidateRecorders(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .Where(r => (r.Target.DeclaringType == typeof(ICandidateActionRecorder) || r.Target.DeclaringType == typeof(CandidateActionRecorder))
                        && r.Target.Name == nameof(ICandidateActionRecorder.RecordAsync))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .ToArray();

    [Fact(DisplayName = "500b: only the candidate dispositions, which ask whether the person may record, call the recorder of a candidate's Action")]
    public void OnlyTheDispositions_RecordACandidatesAction() =>
        Assert.Equal([typeof(CandidateDispositions)], CandidateRecorders(BffTypes.Value));

    [Fact(DisplayName = "500b controls: a call of the seam and one of the recorder fire; a nameof does not")]
    public void TheCandidateRecorderScan_MustFireAndMustNotFire()
    {
        foreach (var control in new[] { typeof(CandidateRecorderControlSeam), typeof(CandidateRecorderControlDirect) })
            Assert.Equal([control], CandidateRecorders(IlCallScan.WithNested(control)));
        Assert.Empty(CandidateRecorders(IlCallScan.WithNested(typeof(CandidateRecorderControlQuiet))));
    }

    /// <summary>The outermost types that reference <see cref="CompletionActionEnqueuer.RecordMissAsync"/> (call or method group).</summary>
    private static Type[] TaskMissedCallers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .Where(r => r.Target.DeclaringType == typeof(CompletionActionEnqueuer) && r.Target.Name == nameof(CompletionActionEnqueuer.RecordMissAsync))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "411c-2: only the miss sweep records a TaskMissed Action (CompletionActionEnqueuer.RecordMissAsync)")]
    public void OnlyTheMissSweep_RecordsTaskMissedActions()
    {
        var callers = TaskMissedCallers(BffTypes.Value);
        Assert.True(callers.SequenceEqual([typeof(MissSweepService)]),
            "A TaskMissed Action is recorded only for a Task the miss sweep decided is missed (task 411c-2). Callers:\n" +
            string.Join("\n", callers.Select(c => c.FullName)));
    }

    [Fact(DisplayName = "411c-2 controls: a call and a method group of RecordMissAsync fire; the completion path and a nameof do not")]
    public void TheTaskMissedCallerScan_MustFireAndMustNotFire()
    {
        foreach (var control in new[] { typeof(TaskMissedCallerControlDirect), typeof(TaskMissedCallerControlMethodGroup) })
            Assert.Equal([control], TaskMissedCallers(IlCallScan.WithNested(control)));
        Assert.Empty(TaskMissedCallers(IlCallScan.WithNested(typeof(TaskMissedCallerControlQuiet))));
    }

    /// <summary>The outermost types that reference <see cref="CompletionActionEnqueuer.RecordPeriodAsync"/> (call or method group).</summary>
    private static Type[] PeriodCallers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .Where(r => r.Target.DeclaringType == typeof(CompletionActionEnqueuer) && r.Target.Name == nameof(CompletionActionEnqueuer.RecordPeriodAsync))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "405b part 2: only the renewal completion intake and the RaiseRenewal handler record a period's completion Action (CompletionActionEnqueuer.RecordPeriodAsync)")]
    public void OnlyTheRenewalPaths_RecordAPeriodsAction()
    {
        var callers = PeriodCallers(BffTypes.Value);
        Assert.True(callers.SequenceEqual([typeof(IpRenewalCompletionIntake), typeof(RaiseRenewalHandler)]),
            "A period's completion Action is recorded only by the two classes that read Rules:IpRenewals:Enabled and verify the period first (task 405b). Callers:\n" +
            string.Join("\n", callers.Select(c => c.FullName)));
    }

    [Fact(DisplayName = "405b part 2 controls: a call and a method group of RecordPeriodAsync fire; the completion path does not")]
    public void ThePeriodCallerScan_MustFireAndMustNotFire()
    {
        foreach (var control in new[] { typeof(PeriodCallerControlDirect), typeof(PeriodCallerControlMethodGroup) })
            Assert.Equal([control], PeriodCallers(IlCallScan.WithNested(control)));
        Assert.Empty(PeriodCallers(IlCallScan.WithNested(typeof(TaskMissedCallerControlQuiet))));
    }

    /// <summary>The outermost types that reference <see cref="EvaluateActionJobHandler.CreateCheckPassJob"/> (call or method group).</summary>
    private static Type[] CheckPassCallers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .Where(r => r.Target.DeclaringType == typeof(EvaluateActionJobHandler) && r.Target.Name == nameof(EvaluateActionJobHandler.CreateCheckPassJob))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "405o: only the starter of the renewal check makes the job of a check pass (EvaluateActionJobHandler.CreateCheckPassJob), once it decided again and kept that it starts it")]
    public void OnlyTheStarter_StartsACheckPass()
    {
        var callers = CheckPassCallers(BffTypes.Value);
        Assert.True(callers.SequenceEqual([typeof(RenewalCheckStarter)]),
            "A check pass is started only by the renewal check (task 405o), which decides again on fresh reads first. Callers:\n" + string.Join("\n", callers.Select(c => c.FullName)));
        var starter = IlCallScan.WithNested(typeof(RenewalCheckStarter)).ToArray();
        Assert.Empty(SubmitsBeforeItsQuestions(starter));
        Assert.Single(IlCallScan.MethodReferences(starter), r => r.Target.DeclaringType == typeof(JobSubmissionService)); // armed: its one submit is seen
    }

    /// <summary>What the starter asks before it submits, in this order.</summary>
    private static readonly string[] AskedBeforeASubmit = [nameof(RenewalCheckService.DecideAgainAsync), nameof(RenewalCheckStore.ClaimStartAsync)];

    /// <summary>The methods of <paramref name="types"/> that submit a job and do not call the questions of <see cref="AskedBeforeASubmit"/> before it, each after the one before.</summary>
    private static string[] SubmitsBeforeItsQuestions(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .GroupBy(r => (r.Caller, r.CallerMethod))
            .Where(body => body.Any(r => r.Target.DeclaringType == typeof(JobSubmissionService)))
            .Where(body => !body.TakeWhile(r => r.Target.DeclaringType != typeof(JobSubmissionService)).Select(r => r.Target.Name).Where(AskedBeforeASubmit.Contains).SequenceEqual(AskedBeforeASubmit))
            .Select(body => $"{IlCallScan.Outermost(body.Key.Caller).Name}.{IlCallScan.SourceMethodName(body.Key.Caller, body.Key.CallerMethod)}")
            .Distinct()
            .ToArray();

    [Fact(DisplayName = "405o controls: a submit with no decision or no claim before it fires, and so does one before the claim; one after both does not")]
    public void TheSubmitScan_MustFireAndMustNotFire()
    {
        foreach (var control in new[] { typeof(StarterControlNoDecision), typeof(StarterControlNoClaim), typeof(StarterControlSubmitFirst) })
            Assert.Equal(new[] { $"{control.Name}.Run" }, SubmitsBeforeItsQuestions(IlCallScan.WithNested(control)));
        Assert.Empty(SubmitsBeforeItsQuestions(IlCallScan.WithNested(typeof(StarterControlInOrder))));
    }

    /// <summary>The outermost types, other than the starter itself, that reference <see cref="RenewalCheckStarter.RunAsync"/> (call or method group).</summary>
    private static Type[] StarterCallers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .Where(r => r.Target.DeclaringType == typeof(RenewalCheckStarter) && r.Target.Name == nameof(RenewalCheckStarter.RunAsync))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => t != typeof(RenewalCheckStarter))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "405o: only the sweep of the renewal check runs its starter")]
    public void OnlyTheSweep_RunsTheStarter()
    {
        var callers = StarterCallers(BffTypes.Value);
        Assert.True(callers.SequenceEqual([typeof(RenewalCheckSweep)]),
            "The starts are made after the walk over the rights, by the sweep (task 405o). Callers:\n" + string.Join("\n", callers.Select(c => c.FullName)));
    }

    [Fact(DisplayName = "405o controls: a call and a method group of the starter fire; a nameof does not")]
    public void TheStarterCallerScan_MustFireAndMustNotFire()
    {
        foreach (var control in new[] { typeof(StarterCallerControlDirect), typeof(StarterCallerControlMethodGroup) })
            Assert.Equal([control], StarterCallers(IlCallScan.WithNested(control)));
        Assert.Empty(StarterCallers(IlCallScan.WithNested(typeof(StarterCallerControlQuiet))));
    }

    [Fact(DisplayName = "405o controls: a call and a method group of CreateCheckPassJob fire; CreateJob and a nameof do not")]
    public void TheCheckPassCallerScan_MustFireAndMustNotFire()
    {
        foreach (var control in new[] { typeof(CheckPassCallerControlDirect), typeof(CheckPassCallerControlMethodGroup) })
            Assert.Equal([control], CheckPassCallers(IlCallScan.WithNested(control)));
        Assert.Equal([typeof(RenewalCheckStarter)], CheckPassCallers(IlCallScan.WithNested(typeof(RenewalCheckStarter)))); // the real caller is seen, and is the one that is allowed
        foreach (var quiet in new[] { typeof(EvaluateProducerControlCreateJob), typeof(CheckPassCallerControlQuiet) })
            Assert.Empty(CheckPassCallers(IlCallScan.WithNested(quiet)));
    }
}

/// <summary>MUST FIRE (order of the starter): the start is kept and submitted, and nothing was decided again.</summary>
internal static class StarterControlNoDecision
{
    internal static async Task Run(RenewalCheckStore store, JobSubmissionService jobs)
    {
        await store.ClaimStartAsync(null!, default, null!, default!, default);
        await jobs.SubmitJobAsync(null!, default);
    }
}

/// <summary>MUST FIRE (order of the starter): the start is not kept before it is submitted.</summary>
internal static class StarterControlNoClaim
{
    internal static async Task Run(RenewalCheckService service, JobSubmissionService jobs)
    {
        await service.DecideAgainAsync(default, null!, default);
        await jobs.SubmitJobAsync(null!, default);
    }
}

/// <summary>MUST FIRE (order of the starter): the start is kept after it was submitted.</summary>
internal static class StarterControlSubmitFirst
{
    internal static async Task Run(RenewalCheckService service, RenewalCheckStore store, JobSubmissionService jobs)
    {
        await service.DecideAgainAsync(default, null!, default);
        await jobs.SubmitJobAsync(null!, default);
        await store.ClaimStartAsync(null!, default, null!, default!, default);
    }
}

/// <summary>MUST NOT FIRE (order of the starter): decided again, kept, submitted.</summary>
internal static class StarterControlInOrder
{
    internal static async Task Run(RenewalCheckService service, RenewalCheckStore store, JobSubmissionService jobs)
    {
        await service.DecideAgainAsync(default, null!, default);
        await store.ClaimStartAsync(null!, default, null!, default!, default);
        await jobs.SubmitJobAsync(null!, default);
    }
}

/// <summary>MUST FIRE (starter pin): a direct call.</summary>
internal static class StarterCallerControlDirect
{
    internal static Task<RenewalStartCounts> Run(RenewalCheckStarter starter) => starter.RunAsync(null!, default!, 1, default, "c", default);
}

/// <summary>MUST FIRE (starter pin): the starter as a method group.</summary>
internal static class StarterCallerControlMethodGroup
{
    internal static Func<Func<Task<RenewalCheckTick?>>, RenewalIdentityAnswer, int, TimeSpan, string, CancellationToken, Task<RenewalStartCounts>> Run(RenewalCheckStarter starter) => starter.RunAsync;
}

/// <summary>MUST NOT FIRE (starter pin): named only.</summary>
internal static class StarterCallerControlQuiet
{
    internal static string Run() => nameof(RenewalCheckStarter.RunAsync);
}

/// <summary>MUST FIRE (check pass pin): a direct call of the factory.</summary>
internal static class CheckPassCallerControlDirect
{
    internal static JobContract Run(Guid action, Guid right, RenewalCheckPassKey key) => EvaluateActionJobHandler.CreateCheckPassJob(action, right, null, key, "c");
}

/// <summary>MUST FIRE (check pass pin): the factory as a method group.</summary>
internal static class CheckPassCallerControlMethodGroup
{
    internal static Func<Guid, Guid, Guid?, RenewalCheckPassKey, string, JobContract> Run() => EvaluateActionJobHandler.CreateCheckPassJob;
}

/// <summary>MUST NOT FIRE (check pass pin): names the factory without calling it.</summary>
internal static class CheckPassCallerControlQuiet
{
    internal static string Run() => nameof(EvaluateActionJobHandler.CreateCheckPassJob);
}

/// <summary>MUST FIRE (renewal period pin): a direct call of the period path.</summary>
internal static class PeriodCallerControlDirect
{
    internal static Task<CompletionRecordResult> Run(CompletionActionEnqueuer enqueuer, RenewalPeriodCompletion completion) =>
        enqueuer.RecordPeriodAsync(completion, "c", CancellationToken.None);
}

/// <summary>MUST FIRE (renewal period pin): the period path as a method group.</summary>
internal static class PeriodCallerControlMethodGroup
{
    internal static Func<RenewalPeriodCompletion, string, CancellationToken, Task<CompletionRecordResult>> Run(CompletionActionEnqueuer enqueuer) => enqueuer.RecordPeriodAsync;
}

/// <summary>MUST FIRE (TaskMissed pin): a direct call of the TaskMissed path.</summary>
internal static class TaskMissedCallerControlDirect
{
    internal static Task<CompletionRecordResult> Run(CompletionActionEnqueuer enqueuer, MissedTask miss) =>
        enqueuer.RecordMissAsync(miss, "c", null, CancellationToken.None);
}

/// <summary>MUST FIRE (TaskMissed pin): the TaskMissed path as a method group.</summary>
internal static class TaskMissedCallerControlMethodGroup
{
    internal static Func<MissedTask, string, Dictionary<Guid, Guid?>?, CancellationToken, Task<CompletionRecordResult>> Run(CompletionActionEnqueuer enqueuer) => enqueuer.RecordMissAsync;
}

/// <summary>MUST NOT FIRE (TaskMissed pin): the completion path of the same enqueuer, and the TaskMissed path named only.</summary>
internal static class TaskMissedCallerControlQuiet
{
    internal static Task<CompletionRecordResult> Run(CompletionActionEnqueuer enqueuer, RecordedTaskOutcome outcome, Spaarke.Rules.Model.CatalogSet catalog) =>
        enqueuer.RecordAsync(outcome, catalog, nameof(CompletionActionEnqueuer.RecordMissAsync) + nameof(CompletionActionEnqueuer.RecordPeriodAsync), CancellationToken.None);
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

internal sealed class CandidateRecorderControlSeam(ICandidateActionRecorder recorder)
{
    internal Task Run(DocketCandidate candidate) => recorder.RecordAsync(candidate, "c", CancellationToken.None);
}

internal sealed class CandidateRecorderControlDirect(CandidateActionRecorder recorder)
{
    internal Task Run(DocketCandidate candidate) => recorder.RecordAsync(candidate, "c", CancellationToken.None);
}

internal static class CandidateRecorderControlQuiet
{
    internal static string Name() => nameof(ICandidateActionRecorder.RecordAsync);
}

/// <summary>MUST FIRE: a submit that keeps no choice.</summary>
internal static class ChoiceControlNone
{
    internal static async Task Run(JobSubmissionService jobs) => await jobs.SubmitJobAsync(EvaluateActionJobHandler.CreateJob(null!, "c"), default);
}

/// <summary>MUST FIRE: the choice is kept after the submit.</summary>
internal static class ChoiceControlAfter
{
    internal static async Task Run(JobSubmissionService jobs)
    {
        await jobs.SubmitJobAsync(EvaluateActionJobHandler.CreateJob(null!, "c"), default);
        await KeepChoiceAsync();
    }

    private static Task KeepChoiceAsync() => Task.CompletedTask;
}

/// <summary>MUST NOT FIRE: the choice is kept first.</summary>
internal static class ChoiceControlBefore
{
    internal static async Task Run(JobSubmissionService jobs)
    {
        await KeepChoiceAsync();
        await jobs.SubmitJobAsync(EvaluateActionJobHandler.CreateJob(null!, "c"), default);
    }

    private static Task KeepChoiceAsync() => Task.CompletedTask;
}
