using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 402 (unified-access-control-r2 condition C1, 2026-12-09): the engine's write routes on <c>sprk_event</c>
/// write app-only and past the writer-only refusal (<see cref="EngineEventWriter"/>, the update route of task 305;
/// <see cref="EngineEventCreator"/> and its seam <see cref="IEngineEventCreator"/>, the create route and atomic claim of task 402). Only
/// the engine's own run handlers, in <c>Services/Rules/Execution</c> (tasks 402 to 417), may call them: never an endpoint, an AI or MCP
/// tool, or a field-mapping path. And only <see cref="EngineEventCreator.CreateAsync"/> may set <see cref="RecordCreationRequest.EngineRoute"/>,
/// the typed route that lifts the stamp refusal (C3).
/// </summary>
/// <remarks>
/// <para><b>Why IL.</b> <see cref="IlCallScan"/> reads compiled method references, so a call inside an async state machine or a lambda counts,
/// and a comment, string or <c>nameof</c> does not.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>EngineWriterControl*</c> fixtures.</para>
/// </remarks>
public class EngineEventWriterCallerGuardTests
{
    /// <summary>The namespace of the engine's run handlers (and its sub-namespaces): the only callers.</summary>
    internal const string EngineNamespace = "Sprk.Bff.Api.Services.Rules.Execution";

    private const string RouteSetter = "set_" + nameof(RecordCreationRequest.EngineRoute);

    private static readonly Type[] Routes = [typeof(EngineEventWriter), typeof(EngineEventCreator), typeof(IEngineEventCreator)];

    /// <summary>
    /// Task 413a-3 (design escalation D7): the one engine run handler outside <c>Services/Rules/Execution</c> that calls a route: recalculation's
    /// apply writes the new-version claim-only row through <see cref="IEngineEventCreator.CreateAsync"/> (app-only, a background run, no
    /// endpoint). Named, never a namespace, so nothing else in <c>Services/Rules/Recalculation</c> gains the route. uac-r2 reviews this entry.
    /// </summary>
    private static readonly Type[] AllowedOutsideTheEngine = [typeof(Sprk.Bff.Api.Services.Rules.Recalculation.RecalculationService)];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    [Fact(DisplayName = "402 C1: only the engine's run handlers in Services/Rules/Execution call the engine write routes on sprk_event")]
    public void OnlyTheEngineCallsItsWriteRoutes()
    {
        var outside = Outside(BffTypes.Value);
        Assert.True(outside.Length == 0,
            "The engine write routes write sprk_event app-only and past the writer-only refusal; only the engine's run handlers in " +
            "Services/Rules/Execution may call them (uac-r2 C1). Outside:\n" + string.Join("\n", outside));

        // The guard is armed: the executor itself is found calling the create route.
        Assert.Contains(Callers(BffTypes.Value), c => c.Type.FullName!.StartsWith(EngineNamespace + ".Core", StringComparison.Ordinal));

        // Task 413a-3: the named exemption is real (recalculation is found calling the create route), and it is the claim create alone, plus
        // (task 405a, uac-r2 re-check of a223f8f2e4 item 2) the app-only READ of a claim's holder, so a holder a person created is refused.
        // Never the release (a delete) or the writer's update routes. uac-r2 reviews this widening.
        var recalculation = Callers(BffTypes.Value).Where(c => AllowedOutsideTheEngine.Contains(c.Type)).ToArray();
        Assert.NotEmpty(recalculation);
        Assert.All(IlCallScan.MethodReferences(AllowedOutsideTheEngine.SelectMany(IlCallScan.WithNested))
                .Where(r => Routes.Contains(r.Target.DeclaringType) && r.Target.Name is not ".ctor"),
            r => Assert.Contains(r.Target.Name, new[] { nameof(IEngineEventCreator.CreateAsync), nameof(IEngineEventCreator.FindClaimAsync) }));
    }

    /// <summary>Task 405n (slice 2c): the one write that closes held changes, and the field write that decides the field they are about.</summary>
    private static readonly IpCloseWriterCallSiteGuardTests.MemberSig ReplaceHeldChanges = IpCloseWriterCallSiteGuardTests.Sig(
        EngineNamespace + ".EngineEventWriter", "ReplaceHeldChangesAsync",
        EngineNamespace + ".EngineRunRoute", EngineNamespace + ".EngineEventHeldReplacement", "System.Threading.CancellationToken");

    [Fact(DisplayName = "405n: only the field write that decides a recalculation's date closes the held changes of it, pinned by full signature")]
    public void OnlyTheFieldWrite_ReplacesHeldChanges()
    {
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        var references = IpCloseWriterCallSiteGuardTests.References(module);
        var allowed = new HashSet<IpCloseWriterCallSiteGuardTests.MemberSig>
        {
            IpCloseWriterCallSiteGuardTests.Sig(EngineNamespace + ".Outcomes.Fields.UpdateFieldHandler", "ReplaceOlderAsync", EngineNamespace + ".EngineRunRoute",
                EngineNamespace + ".EngineEventHeldReplacement", "System.Threading.CancellationToken"),
        };

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, ReplaceHeldChanges, allowed, module);

        Assert.True(problems.Count == 0, "Only UpdateFieldHandler.ReplaceOlderAsync replaces held changes:\n  " + string.Join("\n  ", problems));
    }

    /// <summary>Task 405n (slice 2e): the one write that plans a held renewal Task again, and the executor's step that makes it.</summary>
    private static readonly IpCloseWriterCallSiteGuardTests.MemberSig PlanHeldItemAgain = IpCloseWriterCallSiteGuardTests.Sig(
        EngineNamespace + ".EngineEventWriter", "PlanHeldItemAgainAsync",
        EngineNamespace + ".EngineRunRoute", EngineNamespace + ".EngineEventHeldPlan", "System.Threading.CancellationToken");

    [Fact(DisplayName = "405n: only the executor's one step, in an ordinary run or a check pass, plans a held renewal Task again, pinned by full signature")]
    public void OnlyTheExecutorsStep_PlansAHeldItemAgain()
    {
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        var allowed = new HashSet<IpCloseWriterCallSiteGuardTests.MemberSig> { RenewalWriteProofGuardTests.UpdateHeldItem };

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(IpCloseWriterCallSiteGuardTests.References(module), PlanHeldItemAgain, allowed, module);

        Assert.True(problems.Count == 0, "Only PlanExecutor.UpdateHeldItemAsync, which holds the renewal guard's proof, plans a held item again:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "405n control: another caller of that write fires")]
    public void AnotherCallerThatPlansAHeldItemAgain_Fires()
    {
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(typeof(EngineWriterControlHeldPlan).Assembly.Location);

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(IpCloseWriterCallSiteGuardTests.References(module), PlanHeldItemAgain,
            new HashSet<IpCloseWriterCallSiteGuardTests.MemberSig> { RenewalWriteProofGuardTests.UpdateHeldItem }, null);

        Assert.Contains(problems, p => p.Contains(nameof(EngineWriterControlHeldPlan), StringComparison.Ordinal));
    }

    [Fact(DisplayName = "402 C1 (review F2-1): only the rules evaluation job runs a plan (IPlanExecutor), so no endpoint can hand the executor a made-up plan")]
    public void OnlyTheEvaluationJobRunsAPlan()
    {
        var callers = PlanRunners(BffTypes.Value);
        var outside = callers.Where(c => !AllowedPlanRunners.Contains(c)).ToArray();

        Assert.True(outside.Length == 0,
            "Only the rules evaluation job (task 401) and the interactive service (task 408, which evaluates the plan itself, never takes one from a request) " +
            "may run a plan; the executor writes engine rows app-only under the plan's Action. Found:\n" +
            string.Join("\n", outside.Select(c => c.FullName)));

        // The guard is armed: both allowed callers are found calling it.
        Assert.Contains(typeof(EvaluateActionJobHandler), callers);
        Assert.Contains(typeof(InteractiveRulesService), callers);
    }

    [Fact(DisplayName = "408 guard controls: a plan run from any other class fires; naming the executor does not")]
    public void PlanRunnerDetector_MustFireAndMustNotFire()
    {
        Assert.Contains(typeof(PlanRunnerControlOutsider), PlanRunners(IlCallScan.WithNested(typeof(PlanRunnerControlOutsider))));
        Assert.Empty(PlanRunners([typeof(PlanRunnerControlNameOnly)]));
        Assert.DoesNotContain(typeof(PlanRunnerControlOutsider), AllowedPlanRunners);
    }

    /// <summary>The only classes that hand a plan to the executor: the background job (401) and the interactive service (408).</summary>
    private static readonly Type[] AllowedPlanRunners = [typeof(EvaluateActionJobHandler), typeof(InteractiveRulesService)];

    private static Type[] PlanRunners(IEnumerable<Type> types)
    {
        Type[] executors = [typeof(IPlanExecutor), typeof(PlanExecutor), typeof(NullPlanExecutor)];
        return IlCallScan.MethodReferences(types)
            .Where(r => executors.Contains(r.Target.DeclaringType) && r.Target.Name == nameof(IPlanExecutor.ExecuteAsync))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .ToArray();
    }

    /// <summary>The creates that set an engine route: the engine's own, and a docket candidate's and its Action's (task 500b), which set the intake route only.</summary>
    private static readonly (Type Type, string Method)[] AllowedRouteSetters =
        [(typeof(EngineEventCreator), nameof(EngineEventCreator.CreateAsync)), (typeof(CandidateEventCreator), nameof(CandidateEventCreator.CreateAsync)),
         (typeof(CandidateActionRecorder), "RequestFor")];

    [Fact(DisplayName = "402 C3, 500b: only EngineEventCreator.CreateAsync, CandidateEventCreator.CreateAsync and CandidateActionRecorder.RequestFor set RecordCreationRequest.EngineRoute")]
    public void OnlyTheEngineCreatorSetsTheEngineRoute()
    {
        var setters = Setters(BffTypes.Value);

        Assert.True(setters.All(s => AllowedRouteSetters.Contains(s)),
            "RecordCreationRequest.EngineRoute lifts the engine stamp refusal; only the reviewed creates may set it. Found:\n" +
            string.Join("\n", setters.Select(s => $"{s.Type.FullName}.{s.Method}")));
        Assert.True(AllowedRouteSetters.All(setters.Contains), "every reviewed create is found setting it (the allowance is not stale)");
    }

    private const string CandidateCreatorFile = "/Services/Rules/Execution/Intake/CandidateEventCreator.cs";
    private const string CandidateRecorderFile = "/Services/Rules/Execution/Intake/CandidateActionRecorder.cs";
    private const string WriterFile = "/Services/Rules/Execution/EngineEventWriter.cs";

    /// <summary>What is wrong with who names a run kind: a candidate's create and its Action's name the intake kind and no other, and nobody else but the writer, which refuses it, names it.</summary>
    private static string[] IntakeKindProblems(IEnumerable<(string Path, string Text)> files)
    {
        var problems = new List<string>();
        foreach (var (path, text) in files)
        {
            var kinds = text.Split('\n').Select(SourceScan.StripLineComment)
                .SelectMany(l => System.Text.RegularExpressions.Regex.Matches(l, @"\bEngineRunKind\s*\.\s*(\w+)|\(\s*(EngineRunKind)\s*\)").Select(m => m.Groups[1].Success ? m.Groups[1].Value : "cast"))
                .ToList();
            if (path.EndsWith(CandidateCreatorFile, StringComparison.Ordinal) || path.EndsWith(CandidateRecorderFile, StringComparison.Ordinal))
            {
                if (kinds.Count != 1 || kinds[0] != nameof(EngineRunKind.Intake))
                    problems.Add(path + " names " + string.Join(", ", kinds));
            }
            else if (kinds.Contains(nameof(EngineRunKind.Intake)) && !path.EndsWith(WriterFile, StringComparison.Ordinal))
            {
                problems.Add(path + " names the intake kind");
            }
        }

        return [.. problems];
    }

    [Fact(DisplayName = "500b: a candidate's create and its Action's set the intake kind and no other, and no other class uses that kind")]
    public void TheIntakeKind_IsTheCandidateCreatesAlone()
    {
        var files = SourceScan.ServerSourceFiles().Select(f => (Path: SourceScan.Relative(f).Replace('\\', '/'), Text: SourceScan.ReadText(f))).ToArray();

        Assert.Empty(IntakeKindProblems(files));
        Assert.Contains(files, f => f.Path.EndsWith(CandidateCreatorFile, StringComparison.Ordinal));
        Assert.Contains(files, f => f.Path.EndsWith(CandidateRecorderFile, StringComparison.Ordinal));
    }

    [Theory(DisplayName = "500b controls: another kind, a cast or no kind in the candidate create fires, and the intake kind anywhere else; the real shapes do not")]
    [InlineData(CandidateCreatorFile, "new EngineRunRoute(EngineRunKind.Evaluation, id)", true)]
    [InlineData(CandidateCreatorFile, "new EngineRunRoute(EngineRunKind.Intake, id); new EngineRunRoute(EngineRunKind.Closure, id)", true)]
    [InlineData(CandidateCreatorFile, "new EngineRunRoute((EngineRunKind)11, id)", true)]
    [InlineData(CandidateCreatorFile, "new EngineRunRoute(route.Kind, id)", true)]
    [InlineData(CandidateRecorderFile, "new EngineRunRoute(EngineRunKind.Evaluation, id)", true)]
    [InlineData(CandidateRecorderFile, "new EngineRunRoute(EngineRunKind.Intake, id)", false)]
    [InlineData("/Services/Rules/Execution/Intake/Another.cs", "new EngineRunRoute(EngineRunKind.Intake, id)", true)]
    [InlineData(CandidateCreatorFile, "new EngineRunRoute(EngineRunKind.Intake, id) // not EngineRunKind.Closure", false)]
    [InlineData(WriterFile, "if (route.Kind is EngineRunKind.Intake) return refused;", false)]
    [InlineData("/Services/Rules/Execution/Core/Another.cs", "new EngineRunRoute(EngineRunKind.Evaluation, id)", false)]
    public void TheIntakeKind_Controls(string path, string source, bool fires) =>
        Assert.Equal(fires, IntakeKindProblems([(path, source)]).Length > 0);

    [Fact(DisplayName = "402 C1 guard controls: a call from outside the engine fires (directly, in a lambda, of the seam); naming one does not")]
    public void Detector_MustFireAndMustNotFire()
    {
        Type[] fire = [typeof(EngineWriterControlDirectCall), typeof(EngineWriterControlLambdaCall), typeof(EngineWriterControlSeamCall)];
        Type[] quiet = [typeof(EngineWriterControlNameOnly), typeof(Sprk.Bff.Api.Services.Rules.Execution.ArchControls.EngineWriterControlInsideTheEngine)];

        foreach (var type in fire)
            Assert.True(Outside(IlCallScan.WithNested(type)).Length > 0, type.Name + " must fire");
        foreach (var type in quiet)
            Assert.True(Outside(IlCallScan.WithNested(type)).Length == 0, type.Name + " must not fire");

        Assert.NotEmpty(Setters(IlCallScan.WithNested(typeof(EngineWriterControlRouteSetter))));
        Assert.Empty(Setters([typeof(EngineWriterControlNameOnly)]));
    }

    /// <summary>
    /// The reviewed callers outside the engine's namespace, each allowed ONE route method only (task 409a, design D1, notes/task-409-closure-endpoints.md):
    /// <see cref="Sprk.Bff.Api.Services.Rules.Closures.ClosureService"/> calls <see cref="EngineEventWriter.CloseAsync"/>, which takes only the
    /// <see cref="EngineRunKind.Closure"/> route and requires the closing person; the closing route checks the caller's Write on the Task (route filter)
    /// and on every sibling the close writes, as the caller, before it is reached. Any other route method from it (an update, a create) still fires.
    /// </summary>
    private static readonly (Type Caller, Type Route, string Method, string Reason)[] AllowedOutsideCalls =
    [
        (typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService), typeof(EngineEventWriter), nameof(EngineEventWriter.CloseAsync),
            "task 409a D1: a person's quick close; the route checks Write as the caller on the Task and every sibling first"),
        (typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService), typeof(EngineEventWriter), nameof(EngineEventWriter.ClosureStatusFor),
            "task 409a D1: the outcome-to-status mapping the writer enforces, read so the service builds a close the writer accepts; a pure function that writes nothing"),
        (typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService), typeof(EngineEventWriter), nameof(EngineEventWriter.VersionOf),
            "task 405n: the row version of a held item it read, held against the one the person looked at; a pure function that writes nothing"),
        // Its own row (uac-r2 409a Q6): the confirm is a different write with a different route, so it is not covered by the close's allowance.
        (typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService), typeof(EngineEventWriter), nameof(EngineEventWriter.ConfirmAsync),
            "task 409b D2: a person's confirmation of a held CreateTask item into its Task; takes only the Confirmation route and requires the confirming person; "
            + "the route checks Write as the caller on the item first, then the origin check (EngineTaskOrigin), the right and the run's stored plan"),
        // Its own row (task 411a, design decision 2): the Miss route is a different write, not covered by the close's allowance.
        (typeof(Sprk.Bff.Api.Services.Rules.Sweeps.Miss.MissSweepService), typeof(EngineEventWriter), nameof(EngineEventWriter.MarkMissedAsync),
            "task 411b: the miss sweep (an ADR-036 IScheduledJob, app-only) marks an open, engine-stamped, app-created Task missed once its due date has passed "
            + "in its office's local date; takes only the Miss route; the writer re-reads the row and refuses a person-made row, a watch item, a moved due date "
            + "and a row no longer open, and records the application's own systemuser as the closer"),
    ];

    /// <summary>Whether <paramref name="caller"/> calling <paramref name="route"/>.<paramref name="method"/> is a reviewed outside call.</summary>
    internal static bool IsAllowedOutsideCall(Type caller, Type? route, string method) =>
        AllowedOutsideCalls.Any(a => a.Caller == caller && a.Route == route && a.Method == method);

    [Fact(DisplayName = "409a guard: the closure service calls the engine writer's CloseAsync (and its pure status mapping and row version) and nothing else of the routes")]
    public void TheClosureService_CallsOnlyTheCloseRoute()
    {
        var calls = Callers(BffTypes.Value).Where(c => c.Type == typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService)).ToArray();

        Assert.NotEmpty(calls);
        Assert.Contains(calls, c => c.Route == typeof(EngineEventWriter) && c.Target == nameof(EngineEventWriter.CloseAsync));
        Assert.All(calls, c => Assert.True(IsAllowedOutsideCall(c.Type, c.Route, c.Target),
            $"ClosureService calls {c.Route?.Name}.{c.Target}; only the calls of AllowedOutsideCalls are reviewed"));
    }

    [Fact(DisplayName = "409b guard: the closure service calls the engine writer's ConfirmAsync, and each of its route calls has its own reviewed row")]
    public void TheClosureService_CallsTheConfirmRoute_UnderItsOwnAllowance()
    {
        var calls = Callers(BffTypes.Value).Where(c => c.Type == typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService)).ToArray();

        Assert.Contains(calls, c => c.Route == typeof(EngineEventWriter) && c.Target == nameof(EngineEventWriter.ConfirmAsync));
        Assert.Single(AllowedOutsideCalls, a => a.Method == nameof(EngineEventWriter.ConfirmAsync));
    }

    [Fact(DisplayName = "409b guard controls: the confirm route from any other class fires; the close's allowance does not cover it and the confirm's does not cover an update")]
    public void ConfirmRouteAllowance_MustFireAndMustNotFire()
    {
        var closure = typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService);
        Assert.True(Outside(IlCallScan.WithNested(typeof(EngineWriterControlConfirmCall))).Length > 0, "an outsider calling ConfirmAsync must fire");
        Assert.True(IsAllowedOutsideCall(closure, typeof(EngineEventWriter), nameof(EngineEventWriter.ConfirmAsync)));
        Assert.False(IsAllowedOutsideCall(typeof(EngineWriterControlConfirmCall), typeof(EngineEventWriter), nameof(EngineEventWriter.ConfirmAsync)));
        // Another writer route from the closure service is still not allowed (the creator and the field update).
        Assert.False(IsAllowedOutsideCall(closure, typeof(EngineEventWriter), nameof(EngineEventWriter.UpdateAsync)));
        Assert.False(IsAllowedOutsideCall(closure, typeof(EngineEventCreator), nameof(EngineEventCreator.DecideAssigneeAsync)));
    }

    [Fact(DisplayName = "409a guard controls: the close route from any other class fires; any other route method from the closure service is not allowed")]
    public void CloseRouteAllowance_MustFireAndMustNotFire()
    {
        Assert.True(Outside(IlCallScan.WithNested(typeof(EngineWriterControlCloseCall))).Length > 0, "an outsider calling CloseAsync must fire");
        Assert.True(IsAllowedOutsideCall(typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService), typeof(EngineEventWriter), nameof(EngineEventWriter.CloseAsync)));
        Assert.False(IsAllowedOutsideCall(typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService), typeof(EngineEventWriter), nameof(EngineEventWriter.UpdateAsync)));
        Assert.False(IsAllowedOutsideCall(typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService), typeof(IEngineEventCreator), nameof(IEngineEventCreator.CreateAsync)));
        Assert.False(IsAllowedOutsideCall(typeof(EngineWriterControlCloseCall), typeof(EngineEventWriter), nameof(EngineEventWriter.CloseAsync)));
    }

    /// <summary>
    /// Task 411a (design decision 2; uac-r2 standing rule): the ONLY classes that may call <see cref="EngineEventWriter.MarkMissedAsync"/>, the
    /// Miss route, anywhere in the BFF, the engine's own namespace included. Each also has its row in <see cref="AllowedOutsideCalls"/> when it
    /// sits outside <c>Services/Rules/Execution</c>.
    /// </summary>
    private static readonly Type[] MissRouteCallers = [typeof(Sprk.Bff.Api.Services.Rules.Sweeps.Miss.MissSweepService)];

    private static Type[] MissCallers(IEnumerable<Type> types) =>
        Callers(types).Where(c => c.Route == typeof(EngineEventWriter) && c.Target == nameof(EngineEventWriter.MarkMissedAsync))
            .Select(c => c.Type).Distinct().ToArray();

    [Fact(DisplayName = "411a guard: only the miss sweep calls the engine writer's Miss route (MarkMissedAsync), anywhere in the BFF")]
    public void OnlyTheMissSweep_CallsTheMissRoute()
    {
        var callers = MissCallers(BffTypes.Value);

        Assert.True(callers.All(MissRouteCallers.Contains),
            "Only the miss sweep may mark a Task missed (task 411a): the Miss route closes engine Tasks app-only as the system. Found:\n"
            + string.Join("\n", callers.Where(c => !MissRouteCallers.Contains(c)).Select(c => c.FullName)));
        Assert.True(MissRouteCallers.All(callers.Contains), "every reviewed miss caller is found calling the route (the allowance is not stale)");
    }

    [Fact(DisplayName = "411a guard controls: a Miss route call from any other class fires; naming it does not; the close's allowance does not cover it")]
    public void MissRouteGuard_MustFireAndMustNotFire()
    {
        Assert.Contains(typeof(EngineWriterControlMissCall), MissCallers(IlCallScan.WithNested(typeof(EngineWriterControlMissCall))));
        Assert.DoesNotContain(typeof(EngineWriterControlMissCall), MissRouteCallers);
        Assert.True(Outside(IlCallScan.WithNested(typeof(EngineWriterControlMissCall))).Length > 0, "an outsider calling MarkMissedAsync must fire");
        Assert.Empty(MissCallers([typeof(EngineWriterControlNameOnly)]));
        Assert.False(IsAllowedOutsideCall(typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService), typeof(EngineEventWriter), nameof(EngineEventWriter.MarkMissedAsync)));
        // Inside the engine's namespace the general guard is silent, so the Miss route's own guard is what refuses it there.
        Assert.Contains(typeof(Sprk.Bff.Api.Services.Rules.Execution.ArchControls.EngineWriterControlMissInsideTheEngine),
            MissCallers(IlCallScan.WithNested(typeof(Sprk.Bff.Api.Services.Rules.Execution.ArchControls.EngineWriterControlMissInsideTheEngine))));
    }

    /// <summary>
    /// Task 405b part 2 (ruling R4): the ONLY class that may call <see cref="EngineEventWriter.CloseByActionAsync"/>, the close of a renewal period's
    /// Tasks by the system, anywhere in the BFF, the engine's own namespace included. It reads the renewals switch and IP's row first.
    /// </summary>
    private static readonly Type[] ActionCloseCallers = [typeof(Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalCompletionIntake)];

    private static Type[] ActionClosers(IEnumerable<Type> types) =>
        Callers(types).Where(c => c.Route == typeof(EngineEventWriter) && c.Target == nameof(EngineEventWriter.CloseByActionAsync))
            .Select(c => c.Type).Distinct().ToArray();

    [Fact(DisplayName = "405b part 2 guard: only the renewal completion intake calls the engine writer's close by Action (CloseByActionAsync), anywhere in the BFF")]
    public void OnlyTheRenewalIntake_ClosesByAction()
    {
        var callers = ActionClosers(BffTypes.Value);

        Assert.True(callers.All(ActionCloseCallers.Contains),
            "Only the renewal completion intake may close a period's Tasks by Action (task 405b R4): the route closes engine Tasks app-only as the system. Found:\n"
            + string.Join("\n", callers.Where(c => !ActionCloseCallers.Contains(c)).Select(c => c.FullName)));
        Assert.True(ActionCloseCallers.All(callers.Contains), "every reviewed caller is found calling the route (the allowance is not stale)");
    }

    [Fact(DisplayName = "405b part 2 guard controls: a close by Action from any other class fires, inside the engine's namespace too; naming it does not; no other allowance covers it")]
    public void ActionCloseGuard_MustFireAndMustNotFire()
    {
        Assert.Contains(typeof(EngineWriterControlActionClose), ActionClosers(IlCallScan.WithNested(typeof(EngineWriterControlActionClose))));
        Assert.True(Outside(IlCallScan.WithNested(typeof(EngineWriterControlActionClose))).Length > 0, "an outsider calling CloseByActionAsync must fire");
        Assert.Empty(ActionClosers([typeof(EngineWriterControlNameOnly)]));
        foreach (var other in new[] { typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService), typeof(Sprk.Bff.Api.Services.Rules.Sweeps.Miss.MissSweepService) })
            Assert.False(IsAllowedOutsideCall(other, typeof(EngineEventWriter), nameof(EngineEventWriter.CloseByActionAsync)));
        // Inside the engine's namespace the general guard is silent, so this guard is what refuses it there.
        Assert.Contains(typeof(Sprk.Bff.Api.Services.Rules.Execution.ArchControls.EngineWriterControlActionCloseInsideTheEngine),
            ActionClosers(IlCallScan.WithNested(typeof(Sprk.Bff.Api.Services.Rules.Execution.ArchControls.EngineWriterControlActionCloseInsideTheEngine))));
    }

    private static string[] Outside(IEnumerable<Type> types) =>
        Callers(types)
            .Where(c => !AllowedOutsideTheEngine.Contains(c.Type))
            .Where(c => c.Type.Namespace is not { } ns || (ns != EngineNamespace && !ns.StartsWith(EngineNamespace + ".", StringComparison.Ordinal)))
            .Where(c => !IsAllowedOutsideCall(c.Type, c.Route, c.Target))
            .Select(c => $"{c.Type.FullName}.{c.Method}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static IReadOnlyList<(Type Type, string Method, Type? Route, string Target)> Callers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => Routes.Contains(r.Target.DeclaringType) && r.Target.Name is not ".ctor"
                        && Routes.All(route => IlCallScan.Outermost(r.Caller) != route))
            .Select(r => (IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod), r.Target.DeclaringType, r.Target.Name))
            .ToArray();

    private static IReadOnlyList<(Type Type, string Method)> Setters(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(RecordCreationRequest) && r.Target.Name == RouteSetter)
            .Select(r => (IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)))
            .ToArray();
}

// Compiled control fixtures for EngineEventWriterCallerGuardTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: an outside caller of the create route.</summary>
internal static class EngineWriterControlDirectCall
{
    internal static Task<EngineEventCreateResult> Run(EngineEventCreator creator, EngineRunRoute route, EngineEventCreate create) =>
        creator.CreateAsync(route, create, null, CancellationToken.None);
}

/// <summary>MUST FIRE: an outside caller of the update route, inside a lambda.</summary>
internal static class EngineWriterControlLambdaCall
{
    internal static Func<Task<EngineEventWriteResult>> Run(EngineEventWriter writer, EngineRunRoute route, EngineEventUpdate update) =>
        () => writer.UpdateAsync(route, update, CancellationToken.None);
}

/// <summary>MUST FIRE: an outside caller of the seam.</summary>
internal static class EngineWriterControlSeamCall
{
    internal static Task<bool> Run(IEngineEventCreator creator, EngineRunRoute route) =>
        creator.ReleaseClaimAsync(route, Guid.NewGuid(), "k", CancellationToken.None);
}

/// <summary>MUST FIRE (task 409a): an outside caller of the close route that is not the reviewed closure service.</summary>
internal static class EngineWriterControlCloseCall
{
    internal static Task<EngineEventWriteResult> Run(EngineEventWriter writer, EngineRunRoute route, IReadOnlyList<EngineEventUpdate> closes) =>
        writer.CloseAsync(route, closes, CancellationToken.None);
}

/// <summary>MUST FIRE (task 409b): an outside caller of the confirm route that is not the reviewed closure service.</summary>
internal static class EngineWriterControlConfirmCall
{
    internal static Task<EngineEventWriteResult> Run(EngineEventWriter writer, EngineRunRoute route, EngineEventConfirm confirm) =>
        writer.ConfirmAsync(route, confirm, CancellationToken.None);
}

/// <summary>MUST FIRE (task 411a): a caller of the Miss route that is not the miss sweep.</summary>
internal static class EngineWriterControlMissCall
{
    internal static Task<EngineEventWriteResult> Run(EngineEventWriter writer, EngineRunRoute route, EngineEventMiss miss) =>
        writer.MarkMissedAsync(route, miss, CancellationToken.None);
}

/// <summary>MUST FIRE (task 405n): a caller of the write that plans a held item again that is not the executor's step.</summary>
internal static class EngineWriterControlHeldPlan
{
    internal static Task<EngineEventWriteResult> Run(EngineEventWriter writer, EngineRunRoute route, EngineEventHeldPlan again) =>
        writer.PlanHeldItemAgainAsync(route, again, CancellationToken.None);
}

/// <summary>MUST FIRE (task 405b part 2): a caller of the close by Action that is not the renewal completion intake.</summary>
internal static class EngineWriterControlActionClose
{
    internal static Task<EngineEventWriteResult> Run(EngineEventWriter writer, EngineRunRoute route, EngineEventActionClose close) =>
        writer.CloseByActionAsync(route, close, CancellationToken.None);
}

/// <summary>MUST NOT FIRE: only names the routes.</summary>
internal static class EngineWriterControlNameOnly
{
    internal static string Name() => nameof(EngineEventCreator.CreateAsync) + nameof(EngineEventWriter.CloseByActionAsync) + nameof(RecordCreationRequest.EngineRoute);
}

/// <summary>MUST FIRE (setter): sets the engine route outside the creator.</summary>
internal static class EngineWriterControlRouteSetter
{
    internal static RecordCreationRequest Build(RecordCreationPayload payload) =>
        new("sprk_event", payload) { EngineRoute = new EngineRunRoute(EngineRunKind.Evaluation, Guid.NewGuid()) };
}

/// <summary>MUST FIRE (task 408): a class that is not an allowed plan runner hands the executor a plan.</summary>
internal static class PlanRunnerControlOutsider
{
    internal static Task<PlanExecutionResult> Run(IPlanExecutor executor, PlanExecutionRequest request) =>
        executor.ExecuteAsync(request, CancellationToken.None);
}

/// <summary>MUST NOT FIRE (task 408): only names the executor's method.</summary>
internal static class PlanRunnerControlNameOnly
{
    internal static string Name() => nameof(IPlanExecutor.ExecuteAsync);
}
