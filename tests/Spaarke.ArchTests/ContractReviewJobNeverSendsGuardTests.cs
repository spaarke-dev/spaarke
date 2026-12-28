using System.Reflection;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// specialist-legal-agents-contracts-r2 task 020 (owner decision 2026-12-09; intake-r1 and consolidation-r1 conditions): the general contract
/// review's follow-up job handler (<see cref="ContractReviewJobHandler"/>) is the END of a fixed two-step review, not a runner. It and everything it
/// reaches (<see cref="ContractReviewContinuation"/>, the run store, the staging read, the profile resolver, the payload reader) build NO
/// <see cref="JobContract"/>, call NO <see cref="JobSubmissionService"/> member, use no Service Bus type, and never reach the sender or a dispatcher
/// (<see cref="ContractReviewJobSender"/>, <see cref="ContractEngineDispatchService"/>, <see cref="IntakeEngineDispatcher"/>), so a third durable host
/// (a handler that sends its own next job) cannot grow out of it. The completion handler sends only through the sender and holds no job-type constant.
/// <para><b>Task 021 (redline summary; consolidation-r1's binding condition).</b> The one job type also continues a <c>markup</c> dispatch: the handler then runs
/// <see cref="ContractRedlineContinuation"/> (read <c>markup.json</c>, summarise through the facade, record the <c>change:</c> rows, end the run). That branch is a
/// root of every scan here, not only something the handler happens to reach, and its non-vacuity test proves the redline code was read. The behavioural twin for the
/// markup path is <c>ContractRedlineSummaryTests.Job_OnTheMarkupPath_NeverSendsSubmitsOrSchedulesAnything_OnAnyPath</c>.</para>
/// </summary>
/// <remarks>
/// <para><b>How.</b> Every method reference in the compiled IL of the scanned types (<see cref="IlCallScan.MethodReferences"/>: <c>call</c>,
/// <c>callvirt</c>, <c>newobj</c>, <c>ldftn</c>, <c>ldvirtftn</c>, <c>ldtoken</c> of a method), whatever lambda, local function or state machine wraps
/// it, and every type operand (<see cref="IlCallScan.TypeReferences"/>) of the handler and continuation themselves. The scan follows every call target
/// declared in <c>Sprk.Bff.Api</c> into its own body, once per method (a visited set), so a send cannot be laundered through a helper in another type.
/// A generic method instantiated over a forbidden type (<c>sp.GetService&lt;ContractReviewJobSender&gt;()</c>) is a reference to that type. A must-fire
/// control per forbidden shape and a must-not-fire control prove the scan detects what it claims.</para>
/// <para><b>Enforced by this test, not by prose:</b> "the handler never sends" is a fact of the compiled assembly, so a rule in prose would drift.</para>
/// <para><b>Not covered</b> (as in the other IL guards): a call through an interface or delegate whose target is chosen at run time (the declared target
/// is read, not the implementations — the facade <c>IAgreementAi</c> and the data-access interfaces are such seams and are trusted), static field loads and
/// type initialisers. The behavioural twin is <c>ContractReviewJobTests.Job_NeverSendsSubmitsOrSchedulesAnything_OnAnyPath</c>.</para>
/// <para>This is a guard of its own, not an entry in <c>NoThirdDurableHostGuardTests</c> (that guard is not on this branch); the entry is a follow-up for the
/// branch that has it.</para>
/// </remarks>
public sealed class ContractReviewJobNeverSendsGuardTests
{
    private static readonly Assembly BffAssembly = typeof(ContractReviewJobHandler).Assembly;

    /// <summary>The handler's own types: the handler and the two continuations it runs (the review's and, for a <c>markup</c> dispatch, the redline summary's). Everything else is reached through them.</summary>
    private static Type[] Roots() =>
        IlCallScan.WithNested(typeof(ContractReviewJobHandler))
            .Concat(IlCallScan.WithNested(typeof(ContractReviewContinuation)))
            .Concat(IlCallScan.WithNested(typeof(ContractRedlineContinuation)))
            .ToArray();

    /// <summary>Types no member of which the handler (or anything it reaches) may call, and no generic method may be instantiated over.</summary>
    private static readonly Type[] ForbiddenTypes =
    [
        typeof(JobSubmissionService), typeof(ContractReviewJobSender), typeof(ContractEngineDispatchService), typeof(IntakeEngineDispatcher),
    ];

    /// <summary>Whole namespaces: a Service Bus message, sender or client of any kind.</summary>
    private static readonly string[] ForbiddenNamespaces = ["Azure.Messaging.ServiceBus"];

    /// <summary>Single members that build a job: its idempotency key and its id.</summary>
    private static readonly (Type Type, string Member)[] ForbiddenMembers =
    [
        (typeof(ContractReviewJob), nameof(ContractReviewJob.IdempotencyKey)),
        (typeof(IntakeEngineDispatchId), "JobIdFor"),
    ];

    [Fact(DisplayName = "Task 020: the contract review job handler, and everything it reaches, never builds, sends, submits or schedules a job")]
    public void TheHandlerNeverBuildsOrSendsAJob()
    {
        var violations = Violations(Roots(), BffAssembly).ToList();
        var typeViolations = TypeViolations(Roots()).ToList();

        Assert.True(violations.Count == 0 && typeViolations.Count == 0,
            "The contract review job handler (or something it reaches) builds, sends, submits or schedules a job. The follow-up job is built and sent ONLY by "
            + "ContractReviewJobSender, called from ContractEngineCompletionHandler; the handler is the end of the review and starts nothing. "
            + string.Join("; ", violations.Concat(typeViolations)));
    }

    [Fact(DisplayName = "Task 020: the never-sends scan is not vacuous (it reaches the continuation, the facade call, the run store's outcome write and the payload reader)")]
    public void TheScanReachesTheHandlersWork()
    {
        var references = ReachableReferences(Roots(), BffAssembly).ToList();

        Assert.True(references.Count > 100, $"the scan found only {references.Count} method references; it is not reading the handler's bodies");
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(ContractReviewContinuation) && r.Target.Name == "RunAsync");
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(ContractReviewJob) && r.Target.Name == "ParsePayload");
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(PlaybookRunRecordStore) && r.Target.Name == "RecordPositionOutcomesAsync");
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(PlaybookRunRecordStore) && r.Target.Name == "FailRunIfRunningAsync");
        Assert.Contains(references, r => r.Target.DeclaringType?.Name == "IAgreementAi" && r.Target.Name == "BuildPositionPlanAsync");
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(IntakeEngineStaging) && r.Target.Name == "ReadOutputAsync");
        Assert.True(
            references.Any(r => IlCallScan.Outermost(r.Caller) == typeof(PlaybookRunRecordStore)),
            "the transitive walk must enter the run store's own bodies");
    }

    [Fact(DisplayName = "Task 021: the never-sends scan is not vacuous on the MARKUP path (it reaches the redline continuation, the markup read, the facade's summary call and the run store's redline write)")]
    public void TheScanReachesTheRedlineBranch()
    {
        // The handler itself chooses the redline continuation for a markup dispatch: the branch exists in its bodies.
        var handlerReferences = IlCallScan.MethodReferences(IlCallScan.WithNested(typeof(ContractReviewJobHandler))).ToList();
        Assert.Contains(handlerReferences, r => r.Target.DeclaringType == typeof(ContractRedlineContinuation) && r.Target is ConstructorInfo);
        Assert.Contains(handlerReferences, r => r.Target.DeclaringType == typeof(ContractRedlineContinuation) && r.Target.Name == "RunAsync");

        // Reached from the HANDLER alone (not only because the redline continuation is also a root): the walk follows the handler into the redline code.
        var fromTheHandler = ReachableReferences(IlCallScan.WithNested(typeof(ContractReviewJobHandler)), BffAssembly).ToList();
        Assert.Contains(fromTheHandler, r => IlCallScan.Outermost(r.Caller) == typeof(ContractRedlineContinuation));

        var references = ReachableReferences(Roots(), BffAssembly).ToList();
        Assert.True(
            references.Count(r => IlCallScan.Outermost(r.Caller) == typeof(ContractRedlineContinuation)) > 20,
            "the scan read too little of the redline continuation's bodies to have scanned them");
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(ContractRedlineMarkup) && r.Target.Name == "Read");
        Assert.Contains(references, r => r.Target.DeclaringType?.Name == "IAgreementAi" && r.Target.Name == "SummarizeRedlineAsync");
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(PlaybookRunRecordStore) && r.Target.Name == "RecordRedlineSummaryAsync");
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(PlaybookRunRecordStore) && r.Target.Name == "CompleteRunIfRunningAsync");
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(PlaybookRunRecordStore) && r.Target.Name == "FailRunIfRunningAsync");
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(IntakeEngineStaging) && r.Target.Name == "ReadOutputAsync");
        Assert.True(
            references.Any(r => IlCallScan.Outermost(r.Caller) == typeof(ContractRedlineMarkup)),
            "the transitive walk must enter the markup reader's own bodies");
    }

    [Fact(DisplayName = "Task 021: the redline continuation and the markup reader, scanned alone and transitively, send nothing (must-not-fire on the real code)")]
    public void TheRedlineBranchAloneNeverSends()
    {
        Assert.Empty(Violations(IlCallScan.WithNested(typeof(ContractRedlineContinuation)), BffAssembly));
        Assert.Empty(TypeViolations(IlCallScan.WithNested(typeof(ContractRedlineContinuation))));
        Assert.Empty(Violations(IlCallScan.WithNested(typeof(ContractRedlineMarkup)), BffAssembly));
        Assert.Empty(TypeViolations(IlCallScan.WithNested(typeof(ContractRedlineMarkup))));
    }

    [Fact(DisplayName = "Task 021 (must-fire): a redline-shaped continuation that sends through the sender, however far down, is caught by the same scan")]
    public void ARedlineShapedContinuationThatSendsIsCaught()
    {
        var entry = new[] { typeof(NeverSendsControlRedlineShaped) };

        Assert.Empty(Violations(entry));
        var transitive = Violations(entry, typeof(NeverSendsControlRedlineShaped).Assembly).ToList();
        Assert.Contains(transitive, v => v.StartsWith("NeverSendsControlRedlineHelper::SendNext calls ", StringComparison.Ordinal) && v.Contains("ContractReviewJobSender", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 020: the handler is a registered IJobHandler of the contract review type (the guard scans the handler that runs)")]
    public void TheHandlerIsTheJobHandlerOfTheContractReviewType()
    {
        Assert.True(typeof(IJobHandler).IsAssignableFrom(typeof(ContractReviewJobHandler)));
        Assert.Equal("ContractReview", ContractReviewJob.JobType);
        Assert.NotEmpty(IlCallScan.DeclaredBodies(typeof(ContractReviewJobHandler)));
    }

    [Theory(DisplayName = "Task 020: the never-sends guard fires on each forbidden shape (must-fire controls)")]
    [InlineData(nameof(NeverSendsControlFixtures.SubmitsAJob), "JobSubmissionService")]
    [InlineData(nameof(NeverSendsControlFixtures.SchedulesAJob), "JobSubmissionService")]
    [InlineData(nameof(NeverSendsControlFixtures.SubmitsToANamedQueue), "JobSubmissionService")]
    [InlineData(nameof(NeverSendsControlFixtures.BuildsAJob), "JobContract")]
    [InlineData(nameof(NeverSendsControlFixtures.SendsThroughTheSender), "ContractReviewJobSender")]
    [InlineData(nameof(NeverSendsControlFixtures.ResolvesTheSenderFromTheContainer), "ContractReviewJobSender")]
    [InlineData(nameof(NeverSendsControlFixtures.BuildsTheJobsKey), "IdempotencyKey")]
    [InlineData(nameof(NeverSendsControlFixtures.BuildsAJobId), "JobIdFor")]
    [InlineData(nameof(NeverSendsControlFixtures.UsesAServiceBusSender), "Azure.Messaging.ServiceBus")]
    public void EveryDetectorFiresOnItsControlFixture(string fixtureMethod, string expectedFragment)
    {
        var violations = Violations(IlCallScan.WithNested(typeof(NeverSendsControlFixtures)))
            .Where(v => v.StartsWith($"{nameof(NeverSendsControlFixtures)}::{fixtureMethod} calls ", StringComparison.Ordinal))
            .ToList();

        Assert.Contains(violations, v => v.Contains(expectedFragment, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 020: a typeof or cast of the sender or the submission service is caught (must-fire control)")]
    public void ATypeReferenceToAForbiddenTypeIsCaught()
    {
        var violations = TypeViolations(IlCallScan.WithNested(typeof(NeverSendsControlFixtures))).ToList();

        Assert.Contains(violations, v => v.StartsWith($"{nameof(NeverSendsControlFixtures)}::{nameof(NeverSendsControlFixtures.NamesTheSenderType)}", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith($"{nameof(NeverSendsControlFixtures)}::{nameof(NeverSendsControlFixtures.CastsToTheSubmissionService)}", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 020 (K4): a handler-shaped type that sends through a helper is caught transitively (must-fire control); a direct-only scan misses it")]
    public void AHandlerThatSendsThroughAHelperIsCaughtTransitively()
    {
        var entry = new[] { typeof(NeverSendsControlHandlerShaped) };

        Assert.Empty(Violations(entry));

        var transitive = Violations(entry, typeof(NeverSendsControlHelper).Assembly).ToList();
        Assert.Contains(transitive, v => v.StartsWith("NeverSendsControlHelper::Leaf calls Sprk.Bff.Api.Services.Jobs.JobSubmissionService::SubmitJobAsync", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 020: a handler-shaped type that reads a payload, the run store and the clock is not flagged (must-not-fire control)")]
    public void AReadingHandlerIsNotFlagged()
    {
        Assert.Empty(Violations([typeof(NeverSendsControlReadsOnly)], typeof(NeverSendsControlReadsOnly).Assembly));
        Assert.Empty(TypeViolations([typeof(NeverSendsControlReadsOnly)]));
    }

    [Fact(DisplayName = "Task 020: the completion handler sends only through the sender: no submission service, no job built, no job-type constant in its bodies")]
    public void TheCompletionHandlerSendsOnlyThroughTheSender()
    {
        var types = IlCallScan.WithNested(typeof(ContractEngineCompletionHandler)).ToArray();

        var references = IlCallScan.MethodReferences(types).ToList();
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(ContractReviewJobSender) && r.Target.Name == nameof(ContractReviewJobSender.SendAsync));
        Assert.True(references.Any(r => r.Target.DeclaringType == typeof(PlaybookRunRecordStore)), "the completion handler does call the run store");
        Assert.DoesNotContain(references, r => r.Target.DeclaringType == typeof(JobSubmissionService));
        Assert.DoesNotContain(references, r => r.Target.DeclaringType == typeof(JobContract) && r.Target is ConstructorInfo);
        Assert.DoesNotContain(references, r => r.Target.DeclaringType?.Namespace?.StartsWith("Azure.Messaging.ServiceBus", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(references, r => r.Target.DeclaringType == typeof(ContractReviewJob) && r.Target.Name == nameof(ContractReviewJob.IdempotencyKey));

        // The job type reaches the send through the sender, never as a literal in a method that also calls the run store.
        Assert.DoesNotContain(IlCallScan.StringLoads(types), s => s.Value == ContractReviewJob.JobType);
        Assert.DoesNotContain(IlCallScan.StringLoads(types), s => s.Value.StartsWith("contract-review-", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 020: within the contract engine, only the sender builds the job's key, and only the sender and the handler's own JobType name the job type")]
    public void OnlyTheSenderBuildsTheJob()
    {
        var types = BffAssembly.GetTypes()
            .Where(t => t.Namespace == typeof(ContractReviewJob).Namespace)
            .SelectMany(IlCallScan.WithNested)
            .Distinct()
            .ToArray();
        Assert.Contains(types, t => t == typeof(ContractReviewJobSender));

        var keyBuilders = IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(ContractReviewJob) && r.Target.Name == nameof(ContractReviewJob.IdempotencyKey))
            .Select(r => IlCallScan.Outermost(r.Caller).Name)
            .Distinct()
            .ToList();
        Assert.Equal([nameof(ContractReviewJobSender)], keyBuilders);

        // The job type is a const, so each use is an inlined literal: the sender's job and the handler's JobType property are the only two.
        var typeNameHolders = IlCallScan.StringLoads(types)
            .Where(s => s.Value == ContractReviewJob.JobType)
            .Select(s => IlCallScan.Outermost(s.Caller).Name)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal([nameof(ContractReviewJobHandler), nameof(ContractReviewJobSender)], typeNameHolders);
    }

    // ── The scan ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The method references of <paramref name="roots"/>' own bodies and, when <paramref name="follow"/> is given, of every method they reach that is
    /// declared in that assembly, transitively. Each method is read once (a visited set keyed by its definition), so a cycle ends. An async or iterator
    /// body is read through its state machine's <c>MoveNext</c>.
    /// </summary>
    private static IEnumerable<(Type Caller, MethodBase CallerMethod, MethodBase Target)> ReachableReferences(IEnumerable<Type> roots, Assembly? follow)
    {
        var visited = new HashSet<(Module, int)>();
        var pending = new Queue<MethodBase>();

        void Enqueue(MethodBase method)
        {
            var definition = method.Module.ResolveMethod(method.MetadataToken)!;
            if (visited.Add((definition.Module, definition.MetadataToken)))
            {
                pending.Enqueue(definition);
                if (definition is MethodInfo info && info.GetCustomAttribute<System.Runtime.CompilerServices.StateMachineAttribute>() is not null)
                {
                    Enqueue(IlCallScan.CompiledBody(info)); // the async body lives in the state machine's MoveNext
                }
            }
        }

        foreach (var root in roots)
        {
            foreach (var method in IlCallScan.DeclaredBodies(root))
            {
                Enqueue(method);
            }
        }

        while (pending.TryDequeue(out var current))
        {
            foreach (var target in IlCallScan.ReferencedMethods(current))
            {
                yield return (current.DeclaringType!, current, target);

                if (follow is not null && target.DeclaringType?.Assembly == follow && !target.IsAbstract)
                {
                    Enqueue(target);
                }
            }
        }
    }

    private static IEnumerable<string> Violations(IEnumerable<Type> types, Assembly? follow = null)
    {
        foreach (var (caller, callerMethod, target) in ReachableReferences(types, follow))
        {
            var declaring = target.DeclaringType;
            if (declaring is null)
            {
                continue;
            }

            var declaringName = declaring.IsGenericType ? declaring.GetGenericTypeDefinition() : declaring;
            string? reason = null;
            if (ForbiddenTypes.Contains(declaringName))
            {
                reason = declaringName.Name;
            }
            else if (declaringName == typeof(JobContract) && target is ConstructorInfo)
            {
                reason = "builds a JobContract";
            }
            else if (declaringName.FullName is { } full && ForbiddenNamespaces.Any(ns => full.StartsWith(ns + ".", StringComparison.Ordinal)))
            {
                reason = "Azure.Messaging.ServiceBus";
            }
            else if (ForbiddenMembers.FirstOrDefault(m => m.Type == declaringName && m.Member == target.Name) is { Type: not null } member)
            {
                reason = $"{member.Type.Name}.{member.Member} builds the job";
            }
            else if (target is MethodInfo { IsGenericMethod: true } generic
                     && generic.GetGenericArguments().FirstOrDefault(a => ForbiddenTypes.Contains(a)) is { } argument)
            {
                reason = $"instantiated over {argument.Name}";
            }

            if (reason is not null)
            {
                yield return $"{IlCallScan.Outermost(caller).Name}::{callerMethod.Name} calls {declaringName.FullName}::{target.Name} ({reason})";
            }
        }
    }

    /// <summary>A type operand (<c>typeof</c>, a cast, an <c>is</c>) of a forbidden type in <paramref name="types"/>' own bodies.</summary>
    private static IEnumerable<string> TypeViolations(IEnumerable<Type> types)
    {
        foreach (var (caller, callerMethod, target) in IlCallScan.TypeReferences(types))
        {
            if (ForbiddenTypes.Contains(target) || (target.FullName is { } full && ForbiddenNamespaces.Any(ns => full.StartsWith(ns + ".", StringComparison.Ordinal))))
            {
                yield return $"{IlCallScan.Outermost(caller).Name}::{callerMethod.Name} names the type {target.FullName}";
            }
        }
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="ContractReviewJobNeverSendsGuardTests"/> — never called. Each commits one shape the guard forbids; they live in the
/// test assembly, so they are not themselves violations (the rule scans <c>Sprk.Bff.Api</c>).</summary>
internal static class NeverSendsControlFixtures
{
    internal static Task SubmitsAJob(JobSubmissionService jobs, JobContract job) => jobs.SubmitJobAsync(job);

    internal static Task SchedulesAJob(JobSubmissionService jobs, JobContract job) => jobs.ScheduleJobAsync(job, DateTimeOffset.UtcNow);

    internal static Task SubmitsToANamedQueue(JobSubmissionService jobs, JobContract job) => jobs.SubmitToNamedQueueAsync(job, "q");

    internal static JobContract BuildsAJob() => new() { JobType = "x" };

    internal static Task SendsThroughTheSender(ContractReviewJobSender sender, IntakeEngineDispatchId dispatch) => sender.SendAsync(dispatch, null, CancellationToken.None);

    internal static object? ResolvesTheSenderFromTheContainer(IServiceProvider services) => services.GetService<ContractReviewJobSender>();

    internal static string BuildsTheJobsKey(Guid runId) => ContractReviewJob.IdempotencyKey(runId);

    internal static Guid BuildsAJobId(IntakeEngineDispatchId dispatch) => dispatch.JobIdFor("x");

    internal static Task UsesAServiceBusSender(ServiceBusSender sender) => sender.SendMessageAsync(new ServiceBusMessage());

    internal static Type NamesTheSenderType() => typeof(ContractReviewJobSender);

    internal static bool CastsToTheSubmissionService(object value) => value is JobSubmissionService;
}

/// <summary>NEGATIVE CONTROL for the transitive scan — never called. Handler-shaped: it contains no forbidden call itself; the send is one hop away.</summary>
internal static class NeverSendsControlHandlerShaped
{
    internal static Task Process(JobSubmissionService jobs) => NeverSendsControlHelper.Middle(jobs);

    internal static Func<Task> ViaALambda(JobSubmissionService jobs) => () => NeverSendsControlHelper.Leaf(jobs);
}

internal static class NeverSendsControlHelper
{
    internal static Task Middle(JobSubmissionService jobs) => Leaf(jobs);

    internal static Task Leaf(JobSubmissionService jobs) => jobs.SubmitJobAsync(new JobContract());
}

/// <summary>NEGATIVE CONTROL for the redline branch (task 021) — never called. Shaped like the redline continuation (it reads the markup, then ends the run) but hands
/// the end to a helper that sends the next job through the sender, two hops away.</summary>
internal static class NeverSendsControlRedlineShaped
{
    internal static Task RunAsync(BinaryData markup, ContractReviewJobSender sender, IntakeEngineDispatchId dispatch) =>
        ContractRedlineMarkup.Read(markup).Status == ContractRedlineMarkupStatus.Ok ? EndTheRun(sender, dispatch) : Task.CompletedTask;

    private static Task EndTheRun(ContractReviewJobSender sender, IntakeEngineDispatchId dispatch) => NeverSendsControlRedlineHelper.SendNext(sender, dispatch);
}

internal static class NeverSendsControlRedlineHelper
{
    internal static Task SendNext(ContractReviewJobSender sender, IntakeEngineDispatchId dispatch) => sender.SendAsync(dispatch, null, CancellationToken.None);
}

/// <summary>MUST-NOT-FIRE control: a handler-shaped type that reads a payload and a record, reads the clock and calls itself in a cycle, and sends nothing.</summary>
internal static class NeverSendsControlReadsOnly
{
    internal static bool Process(System.Text.Json.JsonDocument? payload, TimeProvider time) =>
        ContractReviewJob.ParsePayload(payload) is { } dispatch && First(dispatch.RunId, time, 3);

    private static bool First(Guid id, TimeProvider time, int depth) => depth == 0 ? id != Guid.Empty : Second(id, time, depth);

    private static bool Second(Guid id, TimeProvider time, int depth) => time.GetUtcNow() > DateTimeOffset.MinValue && First(id, time, depth - 1);
}
