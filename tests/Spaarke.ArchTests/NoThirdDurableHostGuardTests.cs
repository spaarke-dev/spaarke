using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// NO THIRD DURABLE HOST (spaarke-ai-platform-consolidation-r1 task 022; spec FR-09, NFR-05; design §5.6 condition 5; owner
/// decision 2026-12-06 "two hosts, one contract"). Inside <c>Sprk.Bff.Api</c> exactly one runtime holds multi-step run state across
/// job deliveries: intake's BFF runner. The other durable host, Durable Task, lives outside the BFF (the rules engine project) and
/// <c>ADR001_MinimalApiTests</c> keeps its packages out. This guard stops a third, hand-rolled runner from landing in the BFF.
///
/// <para><b>What a runner is, in compiled code.</b> A durable runner continues a run across deliveries: a delivery stores the run's
/// step state, then enqueues the run's own job type again, and the next delivery reads that state back. The guard reports a
/// <b>continuation</b>: a method body <c>B</c> that runs inside a job delivery (reachable from some <see cref="IJobHandler"/>'s
/// <c>ProcessAsync</c>) such that, all in <c>B</c>'s own IL:</para>
/// <list type="number">
/// <item>it sends a job: a <see cref="JobSubmissionService"/> submit or schedule method, or a <c>ServiceBusSender</c> send or
/// schedule method;</item>
/// <item>it BUILDS a new job of a NAMED job type <c>T</c> served by a handler <c>H</c>: a <c>JobContract.JobType</c> set from a
/// string constant or a static read-only string field (directly, through a local or hoisted local, or through either branch of a
/// conditional), in <c>B</c> or in a <c>JobContract</c> factory <c>B</c> calls; and</item>
/// <item>it calls a member of <c>H</c>'s <b>run store</b> (declared on the store, a base type or an interface of it, or an
/// extension method taking it): a constructor dependency of <c>H</c> declared in <c>H</c>'s assembly, other than
/// <see cref="JobSubmissionService"/>. When <c>B</c> is the store's own code, the delivering handler must hold the store too.</item>
/// </list>
/// <para>(3) is the "stores step or run state" fact: the code that re-enqueues <c>T</c> writes (or reads) through the same
/// collaborator <c>T</c>'s handler keeps its run in. <c>H</c> may be the delivering handler itself (self re-enqueue) or a sibling
/// that hands the run back (intake's engine completion and timeout handlers enqueue <c>IntakeRun</c> after recording a step's
/// result on <c>IntakeRunStore</c>). A store that enqueues its own continuation counts when the run's own family (a handler
/// holding that store) is the delivery.</para>
///
/// <para><b>Why this separates runners from ordinary handlers</b> (master census, task notes): of 24 handlers, only intake's
/// continuation meets all three. A handler that only retries its own unit of work either returns Failure (Service Bus redelivery,
/// ADR-004) or re-sends the DELIVERED contract (<c>JobType = job.JobType</c>), which names no job type, so (2) fails. An ordinary
/// follow-up (post-send, document analysis, re-stamp, re-index) is enqueued by a domain service that does not touch the follow-up
/// handler's dependencies, so (3) fails. The relocation-release retry is enqueued by <c>DocumentContainerRelocator</c> itself (its
/// handler's only dependency) from OTHER features' deliveries, none of which holds the relocator: a service queuing a later retry
/// of its own write is one unit of work, not a run. <c>DetachedPlaybookRunner</c> runs in process and enqueues nothing.</para>
///
/// <para><b>Ratchet.</b> Every type in a continuation (the continued handler, the delivering handler, the type whose body enqueues)
/// must be in <see cref="Allowed"/> (intake's runner; task 063 moves these entries to the extracted runner core) or in
/// <see cref="Baseline"/>. A new continuation fails, naming the types. An entry that no continuation names fails as stale, so both
/// lists only shrink. Baselining a third host is an owner decision (ADR-052, "no third host"), not a test edit.</para>
///
/// <para><b>Limits, stated exactly.</b> IL of the BFF assembly only: calls are followed through concrete methods of that assembly,
/// not through an interface or abstract member, a delegate built elsewhere, reflection, or another assembly. A job type computed at
/// run time, passed in as an argument or read from data is not named. A runner driven by a hosted service or a scheduled job rather
/// than a job delivery is not a continuation here. A store reached only through another object is not "touched", and a store that
/// enqueues its own continuation from a delivery that does not hold it is not counted. These are K1 bypasses (deliberate code in our
/// own repo). Two shapes fail CLOSED (reported though not a runner): a retry that builds a FRESH job of its own named type in the
/// same method that calls one of its handler's collaborators (retry by redelivery, or re-send the delivered contract), and a
/// follow-up enqueued from a method that also calls any collaborator of the follow-up's handler (every same-assembly dependency is a
/// store candidate). Both are recorded in the task notes.</para>
/// <para><b>Known unseen shape (owner decisions 2026-12-09).</b> contracts-r2's fixed two-step runs (general contract review: segment,
/// then plan; redline summary, task 021: markup, then summary; the operation set is closed at these two) each send ONE terminal follow-up
/// job (<c>ContractReviewJobSender</c> → <c>ContractReviewJobHandler</c>) from <c>ContractEngineCompletionHandler</c>, an
/// <c>IEngineCompletionHandler</c> that intake's completion job reaches through the interface, and the follow-up handler resolves
/// <c>PlaybookRunRecordStore</c> from its scope. By the limits above this guard reports nothing for it, so it has no Baseline entry.
/// The owner approved the shape as a one-shot hand-off, not a runner; contracts-r2's own source-scan guard proves the follow-up
/// handler sends nothing. Until task 063l (raised straight after contracts-r2's first master merge) folds it into the runner core's
/// run kinds, <c>ContractReviewJobHandler</c> is the one allowed exception to this census; 063l removes this paragraph.</para>
/// </summary>
public sealed class NoThirdDurableHostGuardTests
{
    /// <summary>The in-process coded-workflow runner: must never read as a durable host.</summary>
    private const string DetachedPlaybookRunner = "Sprk.Bff.Api.Services.Ai.PlaybookRuns.DetachedPlaybookRunner";

    /// <summary>
    /// Intake's BFF runner, the sanctioned BFF durable host (owner decision 2026-12-06; design §5.6). Exact type names with reasons.
    /// Task 063 moves these entries to the extracted runner core when it lands.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Allowed = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Sprk.Bff.Api.Services.Intake.IntakeRunJobHandler"] =
            "ADR-052 sanctioned BFF durable host (intake's runner itself): drives a run through its stages with the sprk_processingjob row (IntakeRunStore) as the state machine",
        ["Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineCompletionJobHandler"] =
            "ADR-052 sanctioned BFF durable host (intake's runner): records an engine step's result on the run, then enqueues the IntakeRun continuation (ContinueAsync)",
        ["Sprk.Bff.Api.Services.Intake.Engine.IntakeEngineTimeoutJobHandler"] =
            "ADR-052 sanctioned BFF durable host (intake's runner): the engine-step timeout; a timed-out repair step continues the run through the completion handler's ContinueAsync",
        ["Sprk.Bff.Api.Services.Jobs.Handlers.IncomingCommunicationJobHandler"] =
            "ADR-052 sanctioned BFF durable host (intake's runner): the email door starts an intake run from the inbound email's own delivery (task 040); it continues none",
        ["Sprk.Bff.Api.Services.Intake.IntakeRunStarter"] =
            "ADR-052 sanctioned BFF durable host (intake's runner): the one place a door creates and first sends a run; reached from a delivery by the email door (task 040)",
    };

    private const string IntakeRunner = "Sprk.Bff.Api.Services.Intake.IntakeRunJobHandler";

    /// <summary>The <see cref="Allowed"/> types that only start a run of <see cref="IntakeRunner"/>.</summary>
    private static readonly IReadOnlySet<string> EmailDoorStarters = new HashSet<string>(StringComparer.Ordinal)
    {
        "Sprk.Bff.Api.Services.Jobs.Handlers.IncomingCommunicationJobHandler",
        "Sprk.Bff.Api.Services.Intake.IntakeRunStarter",
    };

    /// <summary>
    /// Known continuations outside the allowed runner, each with the reason it stays and its ADR. Empty at task 022. May shrink, never
    /// grow: a new entry is an owner decision (a third host), and an entry no continuation names fails as stale.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Baseline = new Dictionary<string, string>(StringComparer.Ordinal);

    private static readonly IReadOnlySet<string> SubmitMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(JobSubmissionService.SubmitJobAsync),
        nameof(JobSubmissionService.SubmitCommunicationJobAsync),
        nameof(JobSubmissionService.SubmitToNamedQueueAsync),
        nameof(JobSubmissionService.ScheduleJobAsync),
    };

    /// <summary>A job sent past <see cref="JobSubmissionService"/>, through a sender from <c>ServiceBusSenderCache</c>.</summary>
    private const string ServiceBusSenderType = "Azure.Messaging.ServiceBus.ServiceBusSender";

    private static readonly IReadOnlySet<string> SenderMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        "SendMessageAsync", "SendMessagesAsync", "ScheduleMessageAsync", "ScheduleMessagesAsync",
    };

    // =============================================================================================
    // The guard
    // =============================================================================================

    [Fact(DisplayName = "Task 022: only intake's runner (plus the shrinking baseline) continues a run across job deliveries in the BFF")]
    public void BffAssembly_WhenScannedForContinuations_FindsOnlyIntakesRunner()
    {
        var handlers = JobHandlers(typeof(Program).Assembly);
        var found = FindContinuations(handlers, handlers.Select(h => (h, (MethodBase)ProcessAsyncOf(h))));
        var problems = FindDrift(found, Allowed, Baseline);

        Assert.True(
            problems.Count == 0,
            "A durable runner stores a run's step state and re-enqueues its own job type to continue it. Inside the BFF only intake's "
            + "runner may do that (ADR-052: two durable hosts, one contract; no third host). Multi-step durable work goes on intake's "
            + "runner behind the durable-workflow contract, or on Durable Task outside the BFF. A handler that retries its own unit of "
            + "work should return Failure (redelivery) or re-send the delivered contract. A new Baseline entry needs the owner's "
            + "decision.\nSTALE: the entry no longer takes part in a continuation; delete it.\n\n"
            + string.Join("\n", problems));

        // The email door may START an intake run (task 040); neither type may take part in any other runner's continuation.
        var strays = StrayStarters(found);
        Assert.True(strays.Count == 0, "Allowed only as starters of intake's runner: " + string.Join("; ", strays));

        // Non-vacuous: the scan read the handlers and found intake's continuation.
        Assert.True(handlers.Count >= 20, $"Only {handlers.Count} job handlers were found; the handler scan is broken.");
        Assert.Contains(found, c => c.Runner == "Sprk.Bff.Api.Services.Intake.IntakeRunJobHandler");
    }

    private static IReadOnlyList<Continuation> StrayStarters(IEnumerable<Continuation> found) =>
        found.Where(c => c.Runner != IntakeRunner && c.Participants.Any(EmailDoorStarters.Contains)).ToList();

    [Fact(DisplayName = "Task 040 must-fire: an email door type that continues another runner is reported; one that starts intake's is not")]
    public void StrayStarters_OnlyAnotherRunnersContinuation_IsReported()
    {
        foreach (var starter in EmailDoorStarters)
        {
            Assert.Single(StrayStarters([new Continuation("Ns.OtherRunner", starter, starter, "Ns.Store", "Ns.Where")]));
            Assert.Empty(StrayStarters([new Continuation(IntakeRunner, starter, starter, "Ns.Store", "Ns.Where")]));
        }
    }

    [Fact(DisplayName = "Task 022: every allowed and baseline entry names a reason and an ADR")]
    public void AllowedAndBaseline_EveryEntry_HasAWrittenReasonAndAnAdr()
    {
        var unexplained = Allowed.Concat(Baseline)
            .Where(kv => kv.Value.Trim().Length < 20 || !kv.Value.Contains("ADR-", StringComparison.Ordinal))
            .Select(kv => kv.Key)
            .ToList();

        Assert.True(unexplained.Count == 0, "Entries need a written reason and an ADR citation (tests/CLAUDE.md): " + string.Join(", ", unexplained));
    }

    // =============================================================================================
    // Must fire: planted runners, compiled into THIS assembly (never a scanned one)
    // =============================================================================================

    [Fact(DisplayName = "Task 022 must-fire: a handler that stores step state and enqueues its own job type is reported by name")]
    public void FindContinuations_PlantedSelfRunner_IsReportedByName()
    {
        var found = FixtureContinuations();
        var problems = FindDrift(found, new Dictionary<string, string>(), new Dictionary<string, string>());

        var runner = typeof(Fixtures.PlantedRunnerJobHandler).FullName!;
        Assert.Contains(found, c => c.Runner == runner && c.Delivery == runner && c.Store == typeof(Fixtures.PlantedRunStore).FullName);
        Assert.Contains(problems, p => p.StartsWith("NEW RUNNER", StringComparison.Ordinal) && p.Contains(runner, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 022 must-fire: a sibling handler that records a step on the run's store and hands the run back is reported")]
    public void FindContinuations_PlantedSiblingContinuation_IsReported()
    {
        var found = FixtureContinuations();

        // The intake shape: the continuation is built by the runner's own factory and enqueued from another handler's delivery.
        Assert.Contains(found, c => c.Runner == typeof(Fixtures.PlantedRunnerJobHandler).FullName
                                    && c.Delivery == typeof(Fixtures.PlantedCompletionJobHandler).FullName
                                    && c.Store == typeof(Fixtures.PlantedRunStore).FullName);
    }

    [Fact(DisplayName = "Task 022 must-fire: a run store that saves a step and enqueues its own handler's job type is reported, with each named-type form")]
    public void FindContinuations_StoreOwnedAndIndirectlyNamedContinuations_AreReported()
    {
        var found = FixtureContinuations();

        // The store enqueues the continuation itself, inside the delivery of the handler that holds it.
        Assert.Contains(found, c => c.Runner == typeof(Fixtures.StoreOwnedRunnerJobHandler).FullName
                                    && c.EnqueuedBy == typeof(Fixtures.SelfContinuingRunStore).FullName);

        // The job type reaches set_JobType through a hoisted local, a sender call, a base-class store member or a conditional.
        Assert.Contains(found, c => c.Runner == typeof(Fixtures.IndirectRunnerJobHandler).FullName && c.Where.Contains("ThroughALocal", StringComparison.Ordinal));
        Assert.Contains(found, c => c.Runner == typeof(Fixtures.IndirectRunnerJobHandler).FullName && c.Where.Contains("ThroughTheSender", StringComparison.Ordinal));
        Assert.Contains(found, c => c.Runner == typeof(Fixtures.IndirectRunnerJobHandler).FullName && c.Where.Contains("ThroughAConditional", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 022: a JobType getter that is not one named load fails loud instead of being guessed")]
    public void JobTypeOf_BranchingGetter_FailsLoud()
    {
        var error = Assert.Throws<InvalidOperationException>(() => JobTypeOf(typeof(BranchingJobTypeHandler)));

        Assert.Contains(nameof(BranchingJobTypeHandler), error.Message, StringComparison.Ordinal);
        Assert.Equal(Fixtures.PlantedRunnerJobHandler.JobTypeName, JobTypeOf(typeof(Fixtures.PlantedRunnerJobHandler)));
    }

    /// <summary>A getter that branches: which job type it serves is not knowable from its IL. Outside <see cref="Fixtures"/> so the
    /// fixture scan does not read it.</summary>
    private sealed class BranchingJobTypeHandler(bool legacy) : IJobHandler
    {
        public string JobType => legacy ? "RunV1" : "RunV2";

        public Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct) => Task.FromResult(JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero));
    }

    // =============================================================================================
    // Must not fire
    // =============================================================================================

    [Fact(DisplayName = "Task 022 must-not-fire: a handler that only retries its own unit of work, and an ordinary follow-up, are not reported")]
    public void FindContinuations_RetryingAndChainingHandlers_AreNotReported()
    {
        var found = FixtureContinuations();
        var silent = new[]
        {
            typeof(Fixtures.RetryingJobHandler).FullName!,
            typeof(Fixtures.ChainingJobHandler).FullName!,
            typeof(Fixtures.FollowUpJobHandler).FullName!,
            typeof(Fixtures.InstrumentedChainingJobHandler).FullName!,
            typeof(Fixtures.InstrumentedFollowUpJobHandler).FullName!,
        };

        Assert.DoesNotContain(found, c => c.Participants.Any(silent.Contains));

        // Only the planted runners (and the stateful control, which fails closed by design) read as runners.
        var planted = new[]
        {
            typeof(Fixtures.PlantedRunnerJobHandler).FullName,
            typeof(Fixtures.StoreOwnedRunnerJobHandler).FullName,
            typeof(Fixtures.IndirectRunnerJobHandler).FullName,
            typeof(Fixtures.StatefulFollowUpJobHandler).FullName,
        };
        Assert.All(found, c => Assert.Contains(c.Runner, planted));
    }

    [Fact(DisplayName = "Task 022 control: an instrumentation-only collaborator is not a run store, but one that also keeps state still is")]
    public void FindContinuations_InstrumentationOnlyCollaborator_IsNotAStore_StatefulOneStillIs()
    {
        var found = FixtureContinuations();

        Assert.True(IsInstrumentationOnly(typeof(Fixtures.PlantedTelemetry)));
        Assert.False(IsInstrumentationOnly(typeof(Fixtures.StatefulTelemetry)));
        Assert.DoesNotContain(found, c => c.Runner == typeof(Fixtures.InstrumentedFollowUpJobHandler).FullName);

        // Must fire: the same chaining shape touching a stateful lookalike is still reported (fail closed).
        Assert.Contains(found, c => c.Runner == typeof(Fixtures.StatefulFollowUpJobHandler).FullName
                                    && c.Delivery == typeof(Fixtures.StatefulChainingJobHandler).FullName
                                    && c.Store == typeof(Fixtures.StatefulTelemetry).FullName);
    }

    [Fact(DisplayName = "Task 022 must-not-fire: a store that queues a retry of its own write from a delivery that does not hold it is not reported")]
    public void FindContinuations_StoreQueuedRetryFromAnotherFeature_IsNotReported()
    {
        var found = FixtureContinuations();

        // The relocation-release shape: OtherFeatureJobHandler reaches RetryQueuingService, which queues a QueuedRetryJobHandler job.
        Assert.DoesNotContain(found, c => c.Runner == typeof(Fixtures.QueuedRetryJobHandler).FullName);
    }

    [Fact(DisplayName = "Task 022 must-not-fire: DetachedPlaybookRunner (in-process) continues nothing, even scanned from every method it declares")]
    public void FindContinuations_DetachedPlaybookRunner_IsNotReported()
    {
        var assembly = typeof(Program).Assembly;
        var detached = assembly.GetType(DetachedPlaybookRunner, throwOnError: true)!;
        var entries = IlCallScan.WithNested(detached)
            .SelectMany(IlCallScan.DeclaredBodies)
            .Where(m => m.GetMethodBody() is not null)
            .Select(m => (detached, m));

        var found = FindContinuations(JobHandlers(assembly), entries);

        Assert.Empty(found);
    }

    // =============================================================================================
    // Negative control: the ratchet reports a new runner and stale entries
    // =============================================================================================

    [Fact(DisplayName = "Task 022 negative control: a new runner, a stale allowed entry and a stale baseline entry are all reported")]
    public void FindDrift_NewRunnerAndStaleEntries_AreAllReported()
    {
        var found = new[]
        {
            new Continuation("Ns.AllowedRunner", "Ns.AllowedRunner", "Ns.AllowedRunner", "Ns.Store", "Ns.AllowedRunner::ProcessAsync"),
            new Continuation("Ns.NewRunner", "Ns.NewSibling", "Ns.NewSibling", "Ns.NewStore", "Ns.NewSibling::ContinueAsync"),
        };
        var allowed = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Ns.AllowedRunner"] = "the sanctioned runner in this control",
            ["Ns.GoneRunner"] = "an allowed runner that no longer continues anything",
        };
        var baseline = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Ns.GoneBaseline"] = "a baselined continuation since removed",
        };

        var problems = FindDrift(found, allowed, baseline);

        Assert.Contains(problems, p => p.StartsWith("NEW RUNNER", StringComparison.Ordinal) && p.Contains("Ns.NewRunner", StringComparison.Ordinal)
                                       && p.Contains("Ns.NewSibling", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("STALE ALLOWED", StringComparison.Ordinal) && p.Contains("Ns.GoneRunner", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("STALE BASELINE", StringComparison.Ordinal) && p.Contains("Ns.GoneBaseline", StringComparison.Ordinal));
        Assert.Equal(3, problems.Count);
    }

    [Fact(DisplayName = "Task 022 positive control: continuations whose types are all allowed or baselined report nothing")]
    public void FindDrift_SanctionedContinuations_ReportNothing()
    {
        var found = new[]
        {
            new Continuation("Ns.Runner", "Ns.Completion", "Ns.Completion", "Ns.Store", "Ns.Completion::ContinueAsync"),
            new Continuation("Ns.Known", "Ns.Known", "Ns.Known", "Ns.KnownStore", "Ns.Known::ProcessAsync"),
        };
        var allowed = new Dictionary<string, string>(StringComparer.Ordinal) { ["Ns.Runner"] = "r", ["Ns.Completion"] = "c" };
        var baseline = new Dictionary<string, string>(StringComparer.Ordinal) { ["Ns.Known"] = "k" };

        Assert.Empty(FindDrift(found, allowed, baseline));
    }

    // =============================================================================================
    // Machinery
    // =============================================================================================

    /// <summary>One continuation: <see cref="Where"/> (in <see cref="EnqueuedBy"/>), run inside <see cref="Delivery"/>'s delivery,
    /// enqueues a new <see cref="Runner"/> job and touches its <see cref="Store"/>. Type names are full names.</summary>
    internal sealed record Continuation(string Runner, string Delivery, string EnqueuedBy, string Store, string Where)
    {
        public IReadOnlyList<string> Participants => new[] { Runner, Delivery, EnqueuedBy }.Distinct().ToList();

        public override string ToString() =>
            $"{Runner} is continued inside {Delivery}'s delivery: {Where} enqueues it and touches its store {Store}";
    }

    /// <summary>Every concrete <see cref="IJobHandler"/> declared in <paramref name="assembly"/>.</summary>
    internal static List<Type> JobHandlers(Assembly assembly) =>
        assembly.GetTypes()
            .Where(t => typeof(IJobHandler).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false })
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

    /// <summary>The continuations among the job-handler fixtures in this file.</summary>
    private static List<Continuation> FixtureContinuations()
    {
        var handlers = JobHandlers(typeof(NoThirdDurableHostGuardTests).Assembly)
            .Where(t => t.DeclaringType == typeof(Fixtures))
            .ToList();
        Assert.Equal(13, handlers.Count); // the fixture set below; a scan that found none would make every control vacuous

        return FindContinuations(handlers, handlers.Select(h => (h, (MethodBase)ProcessAsyncOf(h))));
    }

    /// <summary>
    /// Every continuation (see the class remarks) in the code reachable from <paramref name="deliveries"/>' entry methods, against the
    /// job types <paramref name="handlers"/> serve.
    /// </summary>
    internal static List<Continuation> FindContinuations(
        IReadOnlyCollection<Type> handlers,
        IEnumerable<(Type Delivery, MethodBase Entry)> deliveries)
    {
        var byJobType = handlers.ToLookup(JobTypeOf, StringComparer.Ordinal);
        var found = new List<Continuation>();

        foreach (var group in deliveries.GroupBy(d => d.Delivery))
        {
            var deliveryHolds = RunStoreCandidates(group.Key).ToHashSet();
            foreach (var body in Reach(group.Select(d => d.Entry)))
            {
                var references = IlCallScan.ReferencedMethods(body).ToList();
                if (!references.Any(IsSend))
                {
                    continue;
                }

                var owner = SourceType(body.DeclaringType!);
                foreach (var jobType in BuiltJobTypes(body, depth: 0))
                {
                    foreach (var runner in byJobType[jobType])
                    {
                        // A store's own code counts only inside the delivery of a handler that holds that store (the run's family).
                        var stores = RunStoreCandidates(runner).Where(s => s != owner || deliveryHolds.Contains(s));
                        foreach (var store in stores.Where(s => references.Any(m => TouchesStore(m, s))))
                        {
                            found.Add(new Continuation(
                                runner.FullName!, group.Key.FullName!, owner.FullName!, store.FullName!, IlCallScan.Describe(body)));
                        }
                    }
                }
            }
        }

        return found.Distinct().ToList();
    }

    /// <summary>
    /// A type's possible run stores: its constructor dependencies declared in its own assembly, except the job submitter and
    /// instrumentation-only types (<see cref="IsInstrumentationOnly"/>).
    /// </summary>
    private static IEnumerable<Type> RunStoreCandidates(Type type) =>
        type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType)
            .Where(t => t.Assembly == type.Assembly && !typeof(JobSubmissionService).IsAssignableFrom(t) && !IsInstrumentationOnly(t))
            .Distinct();

    /// <summary>
    /// Whether <paramref name="type"/> is a concrete class whose every instance field (its own and its base types') is a metrics
    /// instrument (<c>System.Diagnostics.Metrics</c>: <c>Meter</c>, <c>Counter&lt;T&gt;</c>, <c>Histogram&lt;T&gt;</c>, ...), an
    /// <see cref="System.Diagnostics.ActivitySource"/> or a logger, with at least one such field. A type like that records counts and
    /// timings; it cannot hold a run's step state, so it is never a run store. Without this, an ordinary follow-up enqueued from a
    /// method that also bumps a counter on the follow-up handler's telemetry (the post-send job: <c>CommunicationService</c> →
    /// <c>CommunicationPostSendJobHandler</c>, which takes <c>CommunicationTelemetry</c>) reads as a continuation. Decided from the
    /// fields, not the name: a "telemetry" type that gains any other field becomes a store candidate again, and an interface or
    /// abstract dependency stays one (fail closed).
    /// </summary>
    internal static bool IsInstrumentationOnly(Type type)
    {
        if (!type.IsClass || type.IsAbstract)
        {
            return false;
        }

        var fields = new List<FieldInfo>();
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            fields.AddRange(t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        }

        return fields.Count > 0 && fields.All(f => IsInstrument(f.FieldType));

        static bool IsInstrument(Type t) =>
            t.Namespace == "System.Diagnostics.Metrics"
            || t == typeof(System.Diagnostics.ActivitySource)
            || (t.IsInterface && t.FullName is { } name && name.StartsWith("Microsoft.Extensions.Logging.ILogger", StringComparison.Ordinal));
    }

    /// <summary>
    /// Whether <paramref name="method"/> is a member of <paramref name="store"/>: an instance member declared on it, on a type
    /// derived from it, on one of its base types or on an interface it implements (never <see cref="object"/>), or an extension
    /// method whose first parameter takes it.
    /// </summary>
    private static bool TouchesStore(MethodBase method, Type store)
    {
        if (method.DeclaringType is not { } declaring || declaring == typeof(object))
        {
            return false;
        }

        if (!method.IsStatic)
        {
            return store.IsAssignableFrom(declaring) || declaring.IsAssignableFrom(store);
        }

        return method.IsDefined(typeof(ExtensionAttribute), inherit: false)
               && method.GetParameters() is [var first, ..]
               && first.ParameterType != typeof(object)
               && first.ParameterType.IsAssignableFrom(store);
    }

    /// <summary>A job send: a <see cref="JobSubmissionService"/> submit or schedule method, or a Service Bus sender's send or schedule.</summary>
    private static bool IsSend(MethodBase method) =>
        method.DeclaringType is { } t
        && ((SubmitMethods.Contains(method.Name) && typeof(JobSubmissionService).IsAssignableFrom(t))
            || (SenderMethods.Contains(method.Name) && t.FullName == ServiceBusSenderType));

    /// <summary>The source type a compiled body belongs to: compiler-generated nesting (closures, state machines) stripped, a
    /// nested type the author declared kept.</summary>
    private static Type SourceType(Type type)
    {
        while (type.DeclaringType is not null
               && (type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) || type.Name.StartsWith('<')))
        {
            type = type.DeclaringType;
        }

        return type;
    }

    /// <summary>
    /// The job types <paramref name="body"/> BUILDS: each <c>JobContract.JobType</c> set from a named string (see
    /// <see cref="NamedString"/>) that reaches the setter directly, through a local or a state machine's hoisted local, or through
    /// either branch of a conditional; in the body itself or in a <c>JobContract</c> factory of the same assembly it calls (three
    /// levels deep). A job type copied from another contract (<c>job.JobType</c>) or passed in is not named.
    /// </summary>
    private static List<string> BuiltJobTypes(MethodBase body, int depth)
    {
        var found = new List<string>();
        var instructions = IlCallScan.Instructions(body);
        for (var k = 0; k < instructions.Count; k++)
        {
            if (instructions[k].OpCode.OperandType != OperandType.InlineMethod)
            {
                continue;
            }

            var target = IlCallScan.Resolve(body, instructions[k].Operand, (module, token, ta, ma) => module.ResolveMethod(token, ta, ma));
            if (target is { Name: "set_JobType" } && target.DeclaringType == typeof(JobContract))
            {
                found.AddRange(Feeders(instructions, k).SelectMany(f => NamedValues(body, instructions, f)));
            }
            else if (depth < 3 && target is MethodInfo factory && factory.ReturnType == typeof(JobContract)
                     && factory.Module == body.Module && factory.GetMethodBody() is not null)
            {
                found.AddRange(BuiltJobTypes(IlCallScan.CompiledBody(factory), depth + 1));
            }
        }

        return found.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>The instructions whose value can reach the setter at <paramref name="k"/>: the one before it, and each one followed by
    /// an unconditional branch to it (the other arm of a conditional).</summary>
    private static IEnumerable<int> Feeders(IReadOnlyList<IlCallScan.IlInstruction> instructions, int k)
    {
        if (k > 0)
        {
            yield return k - 1;
        }

        for (var j = 0; j + 1 < k; j++)
        {
            var next = instructions[j + 1];
            if ((next.OpCode == OpCodes.Br || next.OpCode == OpCodes.Br_S) && next.Operand == instructions[k].Offset)
            {
                yield return j;
            }
        }
    }

    /// <summary>The named strings instruction <paramref name="at"/> loads: a named string itself, or every named string stored into the
    /// local or the (hoisted-local) field it loads.</summary>
    private static IEnumerable<string> NamedValues(MethodBase body, IReadOnlyList<IlCallScan.IlInstruction> instructions, int at)
    {
        var load = instructions[at];
        if (NamedString(body, load) is { } direct)
        {
            yield return direct;
            yield break;
        }

        Func<IlCallScan.IlInstruction, bool>? storesSame = LocalIndex(load, Loads) is { } local
            ? i => LocalIndex(i, Stores) == local
            : load.OpCode == OpCodes.Ldfld
                ? i => i.OpCode == OpCodes.Stfld && i.Operand == load.Operand
                : null;
        if (storesSame is null)
        {
            yield break;
        }

        for (var p = 1; p < instructions.Count; p++)
        {
            if (storesSame(instructions[p]) && NamedString(body, instructions[p - 1]) is { } stored)
            {
                yield return stored;
            }
        }
    }

    private static readonly OpCode[] Loads = [OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Ldloc_2, OpCodes.Ldloc_3, OpCodes.Ldloc_S, OpCodes.Ldloc];
    private static readonly OpCode[] Stores = [OpCodes.Stloc_0, OpCodes.Stloc_1, OpCodes.Stloc_2, OpCodes.Stloc_3, OpCodes.Stloc_S, OpCodes.Stloc];

    /// <summary>The local index an <c>ldloc</c> / <c>stloc</c> form (<paramref name="forms"/>: the four short forms, then the S and long forms) names.</summary>
    private static int? LocalIndex(IlCallScan.IlInstruction instruction, OpCode[] forms)
    {
        var index = Array.IndexOf(forms, instruction.OpCode);
        return index switch
        {
            < 0 => null,
            < 4 => index,
            _ => instruction.Operand,
        };
    }

    /// <summary>
    /// The string a NAMED load yields: an <c>ldstr</c> (what a <c>const</c> compiles to), or an <c>ldsfld</c> of a static read-only
    /// string field (read after its type initializer; a failure there fails loud). Null for any other instruction.
    /// </summary>
    private static string? NamedString(MethodBase body, IlCallScan.IlInstruction instruction)
    {
        if (instruction.OpCode == OpCodes.Ldstr)
        {
            return body.Module.ResolveString(instruction.Operand);
        }

        if (instruction.OpCode != OpCodes.Ldsfld
            || IlCallScan.Resolve(body, instruction.Operand, (module, token, ta, ma) => module.ResolveField(token, ta, ma)) is not
            { IsStatic: true, IsInitOnly: true } field
            || field.FieldType != typeof(string))
        {
            return null;
        }

        try
        {
            return (string?)field.GetValue(null);
        }
        catch (Exception ex) when (ex is TypeInitializationException or TargetInvocationException)
        {
            throw new InvalidOperationException(
                $"Reading {field.DeclaringType?.FullName}.{field.Name} (a job type candidate in {IlCallScan.Describe(body)}) ran a type "
                + "initializer that failed; the guard cannot name the job type.", ex);
        }
    }

    /// <summary>
    /// The job type a handler serves: its <c>JobType</c> getter must be exactly one named load and a return (no-ops aside). Anything
    /// else (a branch, a fallback, an instance field) fails loud rather than being guessed.
    /// </summary>
    internal static string JobTypeOf(Type handler)
    {
        var getter = InterfaceTarget(handler, "get_" + nameof(IJobHandler.JobType));
        var significant = IlCallScan.Instructions(getter).Where(i => i.OpCode != OpCodes.Nop).ToList();
        if (significant is [var load, var ret] && ret.OpCode == OpCodes.Ret && NamedString(getter, load) is { } jobType)
        {
            return jobType;
        }

        throw new InvalidOperationException(
            $"{handler.FullName}.JobType is not one string constant or static read-only field; the guard cannot tell which job type it serves.");
    }

    private static MethodInfo ProcessAsyncOf(Type handler) => InterfaceTarget(handler, nameof(IJobHandler.ProcessAsync));

    private static MethodInfo InterfaceTarget(Type handler, string member)
    {
        var map = handler.GetInterfaceMap(typeof(IJobHandler));
        return map.TargetMethods[Array.FindIndex(map.InterfaceMethods, m => m.Name == member)];
    }

    /// <summary>
    /// The compiled bodies reachable from <paramref name="entries"/>: each entry (an async / iterator method by its state machine's
    /// <c>MoveNext</c>) and, transitively, every method or constructor of the SAME assembly they call, load as a delegate or
    /// construct, when it has a body. Interface and abstract members are not followed.
    /// </summary>
    private static List<MethodBase> Reach(IEnumerable<MethodBase> entries)
    {
        var result = new List<MethodBase>();
        var seen = new HashSet<(Module, int, Type?)>();
        var queue = new Queue<MethodBase>();
        Module? module = null;

        void Visit(MethodBase method)
        {
            var body = method is MethodInfo info ? IlCallScan.CompiledBody(info) : method;
            module ??= body.Module;
            if (body.Module != module || body.IsAbstract || body.GetMethodBody() is null)
            {
                return;
            }

            if (seen.Add((body.Module, body.MetadataToken, body.DeclaringType)))
            {
                result.Add(body);
                queue.Enqueue(body);
            }
        }

        foreach (var entry in entries)
        {
            Visit(entry);
        }

        while (queue.Count > 0)
        {
            foreach (var target in IlCallScan.ReferencedMethods(queue.Dequeue()))
            {
                Visit(target);
            }
        }

        return result;
    }

    /// <summary>
    /// The drift between the continuations found and the sanctioned set: a continuation with a participant in neither
    /// <paramref name="allowed"/> nor <paramref name="baseline"/> is a NEW RUNNER; an allowed or baseline entry that no continuation
    /// names is STALE.
    /// </summary>
    internal static List<string> FindDrift(
        IReadOnlyCollection<Continuation> found,
        IReadOnlyDictionary<string, string> allowed,
        IReadOnlyDictionary<string, string> baseline)
    {
        var problems = new List<string>();
        foreach (var continuation in found)
        {
            var unsanctioned = continuation.Participants.Where(t => !allowed.ContainsKey(t) && !baseline.ContainsKey(t)).ToList();
            if (unsanctioned.Count > 0)
            {
                problems.Add($"NEW RUNNER: {continuation}. Not allowed: {string.Join(", ", unsanctioned)}.");
            }
        }

        var named = found.SelectMany(c => c.Participants).ToHashSet(StringComparer.Ordinal);
        problems.AddRange(allowed.Keys.Where(k => !named.Contains(k)).Select(k => $"STALE ALLOWED: {k} takes part in no continuation. Delete its Allowed entry."));
        problems.AddRange(baseline.Keys.Where(k => !named.Contains(k)).Select(k => $"STALE BASELINE: {k} takes part in no continuation. Delete its Baseline entry."));
        return problems;
    }

    // =============================================================================================
    // Compiled fixtures for the controls (THIS assembly, never a scanned one). Never run: only their IL is read.
    // =============================================================================================

    internal static class Fixtures
    {
        /// <summary>A run's stored step state, read and written by key.</summary>
        internal sealed class PlantedRunStore
        {
            public Task<int> ReadNextStepAsync(string runId, CancellationToken ct) => Task.FromResult(runId.Length);

            public Task SaveStepAsync(string runId, int step, CancellationToken ct) => Task.CompletedTask;
        }

        /// <summary>MUST FIRE: runs one step, stores it, and enqueues its own job type to continue the run.</summary>
        internal sealed class PlantedRunnerJobHandler(PlantedRunStore store, JobSubmissionService jobs) : IJobHandler
        {
            public const string JobTypeName = "PlantedRun";

            public string JobType => JobTypeName;

            public static JobContract CreateJob(string runId) => new() { JobType = JobTypeName, SubjectId = runId, IdempotencyKey = $"planted-run-{runId}" };

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                var step = await store.ReadNextStepAsync(job.SubjectId, ct);
                await store.SaveStepAsync(job.SubjectId, step + 1, ct);
                if (step < 3)
                {
                    await jobs.SubmitJobAsync(new JobContract { JobType = JobTypeName, SubjectId = job.SubjectId }, ct);
                }

                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }
        }

        /// <summary>MUST FIRE (intake's shape): records an external step's result on the run, then hands the run back.</summary>
        internal sealed class PlantedCompletionJobHandler(PlantedRunStore store, JobSubmissionService jobs) : IJobHandler
        {
            public string JobType => "PlantedCompletion";

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                await ContinueAsync(store, jobs, job.SubjectId, ct);
                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }

            private static async Task ContinueAsync(PlantedRunStore store, JobSubmissionService jobs, string runId, CancellationToken ct)
            {
                await store.SaveStepAsync(runId, 2, ct);
                await jobs.SubmitJobAsync(PlantedRunnerJobHandler.CreateJob(runId), ct);
            }
        }

        /// <summary>Its unit of work.</summary>
        internal interface IRetryableWork
        {
            Task RunAsync(string subjectId, CancellationToken ct);
        }

        /// <summary>MUST NOT FIRE: a bounded retry of its own unit of work, re-sending the delivered contract with a later attempt.</summary>
        internal sealed class RetryingJobHandler(IRetryableWork work, JobSubmissionService jobs, TimeProvider time) : IJobHandler
        {
            public string JobType => "PlantedRetrying";

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                try
                {
                    await work.RunAsync(job.SubjectId, ct);
                }
                catch (TimeoutException) when (job.Attempt < job.MaxAttempts)
                {
                    var again = new JobContract
                    {
                        JobType = job.JobType,
                        SubjectId = job.SubjectId,
                        CorrelationId = job.CorrelationId,
                        IdempotencyKey = job.IdempotencyKey,
                        Attempt = job.Attempt + 1,
                        MaxAttempts = job.MaxAttempts,
                        Payload = job.Payload,
                    };
                    await jobs.ScheduleJobAsync(again, time.GetUtcNow().AddMinutes(job.Attempt), ct);
                }

                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }
        }

        /// <summary>A follow-up handler with a store of its own.</summary>
        internal sealed class FollowUpStore
        {
            public Task WriteAsync(string subjectId, CancellationToken ct) => Task.CompletedTask;
        }

        /// <summary>MUST NOT FIRE: the follow-up a chaining handler enqueues; it writes its store and enqueues nothing.</summary>
        internal sealed class FollowUpJobHandler(FollowUpStore store) : IJobHandler
        {
            public const string JobTypeName = "PlantedFollowUp";

            public string JobType => JobTypeName;

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                await store.WriteAsync(job.SubjectId, ct);
                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }
        }

        /// <summary>Instrumentation only: a meter and counters, no other state (the <c>CommunicationTelemetry</c> shape).</summary>
        internal sealed class PlantedTelemetry : IDisposable
        {
            private readonly System.Diagnostics.Metrics.Meter _meter = new("Spaarke.ArchTests.PlantedTelemetry");
            private readonly System.Diagnostics.Metrics.Counter<long> _queued;

            public PlantedTelemetry() => _queued = _meter.CreateCounter<long>("planted.queued");

            public void RecordQueued() => _queued.Add(1);

            public void Dispose() => _meter.Dispose();
        }

        /// <summary>Looks like telemetry, but keeps per-subject state beside its counter: a store candidate.</summary>
        internal sealed class StatefulTelemetry
        {
            private readonly System.Diagnostics.Metrics.Counter<long> _queued =
                new System.Diagnostics.Metrics.Meter("Spaarke.ArchTests.StatefulTelemetry").CreateCounter<long>("stateful.queued");
            private readonly Dictionary<string, int> _stepBySubject = new(StringComparer.Ordinal);

            public void RecordQueued(string subjectId)
            {
                _queued.Add(1);
                _stepBySubject[subjectId] = _stepBySubject.TryGetValue(subjectId, out var step) ? step + 1 : 1;
            }
        }

        /// <summary>A follow-up handler that also takes the instrumentation-only telemetry.</summary>
        internal sealed class InstrumentedFollowUpJobHandler(FollowUpStore store, PlantedTelemetry telemetry) : IJobHandler
        {
            public const string JobTypeName = "PlantedInstrumentedFollowUp";

            public string JobType => JobTypeName;

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                telemetry.RecordQueued();
                await store.WriteAsync(job.SubjectId, ct);
                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }
        }

        /// <summary>
        /// MUST NOT FIRE: the post-send shape. A step enqueues an ordinary follow-up and bumps a counter on the follow-up handler's
        /// telemetry, which holds no state.
        /// </summary>
        internal sealed class InstrumentedChainingJobHandler(PlantedTelemetry telemetry, JobSubmissionService jobs) : IJobHandler
        {
            public string JobType => "PlantedInstrumentedChaining";

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                await jobs.SubmitJobAsync(new JobContract { JobType = InstrumentedFollowUpJobHandler.JobTypeName, SubjectId = job.SubjectId }, ct);
                telemetry.RecordQueued();
                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }
        }

        /// <summary>A follow-up handler whose "telemetry" keeps state.</summary>
        internal sealed class StatefulFollowUpJobHandler(StatefulTelemetry telemetry) : IJobHandler
        {
            public const string JobTypeName = "PlantedStatefulFollowUp";

            public string JobType => JobTypeName;

            public Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                telemetry.RecordQueued(job.SubjectId);
                return Task.FromResult(JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero));
            }
        }

        /// <summary>
        /// MUST FIRE (control for the instrumentation rule): the same shape, but the collaborator it touches keeps state, so the
        /// guard still reports it.
        /// </summary>
        internal sealed class StatefulChainingJobHandler(StatefulTelemetry telemetry, JobSubmissionService jobs) : IJobHandler
        {
            public string JobType => "PlantedStatefulChaining";

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                await jobs.SubmitJobAsync(new JobContract { JobType = StatefulFollowUpJobHandler.JobTypeName, SubjectId = job.SubjectId }, ct);
                telemetry.RecordQueued(job.SubjectId);
                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }
        }

        /// <summary>MUST NOT FIRE: an ordinary pipeline step that does its own work, then enqueues a different job type.</summary>
        internal sealed class ChainingJobHandler(IRetryableWork work, JobSubmissionService jobs) : IJobHandler
        {
            public string JobType => "PlantedChaining";

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                await work.RunAsync(job.SubjectId, ct);
                await jobs.SubmitJobAsync(new JobContract { JobType = FollowUpJobHandler.JobTypeName, SubjectId = job.SubjectId }, ct);
                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }
        }

        /// <summary>A run store that saves a step and enqueues its handler's next delivery itself.</summary>
        internal sealed class SelfContinuingRunStore(JobSubmissionService jobs)
        {
            public async Task SaveAndContinueAsync(string runId, int step, CancellationToken ct)
            {
                await SaveAsync(runId, step, ct);
                await jobs.SubmitJobAsync(new JobContract { JobType = StoreOwnedRunnerJobHandler.JobTypeName, SubjectId = runId }, ct);
            }

            private Task SaveAsync(string runId, int step, CancellationToken ct) => Task.CompletedTask;
        }

        /// <summary>MUST FIRE: the continuation is enqueued by the run store the handler holds.</summary>
        internal sealed class StoreOwnedRunnerJobHandler(SelfContinuingRunStore store) : IJobHandler
        {
            public const string JobTypeName = "PlantedStoreOwnedRun";

            public string JobType => JobTypeName;

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                await store.SaveAndContinueAsync(job.SubjectId, job.Attempt, ct);
                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }
        }

        /// <summary>A store whose write is declared on its base type.</summary>
        internal abstract class RunStoreBase
        {
            public Task SaveAsync(string runId, CancellationToken ct) => Task.CompletedTask;
        }

        internal sealed class IndirectRunStore : RunStoreBase;

        /// <summary>MUST FIRE: the same continuation, with the job type reaching the setter indirectly and the job sent past the submitter.</summary>
        internal sealed class IndirectRunnerJobHandler(IndirectRunStore store, JobSubmissionService jobs, ServiceBusSender sender) : IJobHandler
        {
            public const string JobTypeName = "PlantedIndirectRun";

            public string JobType => JobTypeName;

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                await ThroughALocalAsync(job.SubjectId, ct);
                await ThroughTheSenderAsync(job.SubjectId, ct);
                await ThroughAConditionalAsync(job.SubjectId, job.Attempt > 1, ct);
                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }

            private async Task ThroughALocalAsync(string runId, CancellationToken ct)
            {
                var jobType = JobTypeName; // lives across the await: a hoisted field of the state machine
                await store.SaveAsync(runId, ct);
                await jobs.SubmitJobAsync(new JobContract { JobType = jobType, SubjectId = runId }, ct);
            }

            private async Task ThroughTheSenderAsync(string runId, CancellationToken ct)
            {
                await store.SaveAsync(runId, ct);
                var next = new JobContract { JobType = JobTypeName, SubjectId = runId };
                await sender.SendMessageAsync(new ServiceBusMessage(JsonSerializer.Serialize(next)), ct);
            }

            private async Task ThroughAConditionalAsync(string runId, bool finishing, CancellationToken ct)
            {
                await store.SaveAsync(runId, ct);
                var next = new JobContract { JobType = finishing ? FollowUpJobHandler.JobTypeName : JobTypeName, SubjectId = runId };
                await jobs.SubmitJobAsync(next, ct);
            }
        }

        /// <summary>A domain service that queues a later retry of its own write when the write cannot be done now.</summary>
        internal sealed class RetryQueuingService(JobSubmissionService jobs)
        {
            public async Task WriteOrQueueRetryAsync(string subjectId, CancellationToken ct)
            {
                if (!await TryWriteAsync(subjectId, ct))
                {
                    await jobs.SubmitJobAsync(new JobContract { JobType = QueuedRetryJobHandler.JobTypeName, SubjectId = subjectId }, ct);
                }
            }

            public Task<bool> TryWriteAsync(string subjectId, CancellationToken ct) => Task.FromResult(subjectId.Length > 0);
        }

        /// <summary>MUST NOT FIRE (the relocation-release shape): the queued retry's handler, which never re-enqueues itself.</summary>
        internal sealed class QueuedRetryJobHandler(RetryQueuingService service) : IJobHandler
        {
            public const string JobTypeName = "PlantedQueuedRetry";

            public string JobType => JobTypeName;

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                await service.TryWriteAsync(job.SubjectId, ct);
                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }
        }

        /// <summary>Another feature's service that reaches the retry-queuing service.</summary>
        internal sealed class OtherFeatureService(RetryQueuingService retry)
        {
            public Task DoAsync(string subjectId, CancellationToken ct) => retry.WriteOrQueueRetryAsync(subjectId, ct);
        }

        /// <summary>MUST NOT FIRE: another feature's delivery, which does not hold the retry-queuing service, reaches its retry.</summary>
        internal sealed class OtherFeatureJobHandler(OtherFeatureService feature) : IJobHandler
        {
            public string JobType => "PlantedOtherFeature";

            public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
            {
                await feature.DoAsync(job.SubjectId, ct);
                return JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero);
            }
        }
    }
}
