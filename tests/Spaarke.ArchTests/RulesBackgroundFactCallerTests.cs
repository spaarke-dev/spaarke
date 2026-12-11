using System.Reflection;
using Sprk.Bff.Api.Services.Rules.Facts;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 401 (review R4a-6): only a background job type (a type that implements the job-handler or the scheduled-job contract) asks the
/// fact resolver for the managed-identity caller, <see cref="FactCaller.ForBackgroundRun"/>. That caller reads a walled right, so a
/// request-path type (an endpoint, a service a user calls) that built one would read facts the signed-in user cannot. A request path asks
/// as <see cref="FactCaller.ForUser"/>.
/// </summary>
/// <remarks>
/// <para><b>How.</b> The compiled IL of every type of <c>Sprk.Bff.Api</c> (<see cref="IlCallScan"/>, so a call inside an async state
/// machine counts for its declaring type): each type that references <c>FactCaller.ForBackgroundRun</c> must be, or be nested in, a type
/// that implements the job-handler or the scheduled-job contract. The fact caller's own file is the definition and is exempt.</para>
/// <para><b>Enforced by this test.</b> A must-fire control (an endpoint-shaped type that calls it) and a must-not-fire control (a job
/// handler that calls it).</para>
/// <para><b>Not covered:</b> a call through reflection or a delegate, and a job handler that hands its caller to a request-path type.</para>
/// </remarks>
public sealed class RulesBackgroundFactCallerTests
{
    private static readonly string[] BackgroundInterfaces = ["IJobHandler", "IScheduledJob"];

    [Fact(DisplayName = "Task 401 (R4a-6): only job handlers and scheduled jobs call FactCaller.ForBackgroundRun")]
    public void OnlyBackgroundJobTypesBuildTheBackgroundCaller()
    {
        var types = typeof(FactCaller).Assembly.GetTypes();
        var callers = Callers(types).ToList();

        Assert.True(callers.Any(c => c.Name == "EvaluateActionJobHandler"), "the scan did not see the evaluation job call; the guard is vacuous");
        var violations = callers.Where(c => !IsBackgroundJob(c)).Select(c => c.FullName).ToList();
        Assert.True(violations.Count == 0,
            "FactCaller.ForBackgroundRun reads walled rights as the BFF identity: only an IJobHandler or IScheduledJob may call it. Found in: "
            + string.Join(", ", violations));
    }

    [Fact(DisplayName = "Task 401 (R4a-6): the guard fires on an endpoint-shaped type that builds the background caller (must-fire control)")]
    public void TheGuardFiresOnARequestPathType()
    {
        var callers = Callers([typeof(BackgroundCallerControlEndpoint)]).ToList();

        Assert.Contains(typeof(BackgroundCallerControlEndpoint), callers);
        Assert.Contains(callers, c => !IsBackgroundJob(c));
    }

    [Fact(DisplayName = "Task 401 (R4a-6): the guard does not fire on a job handler that builds the background caller (must-not-fire control)")]
    public void TheGuardDoesNotFireOnAJobHandler()
    {
        var callers = Callers([typeof(BackgroundCallerControlJob)]).ToList();

        Assert.Contains(typeof(BackgroundCallerControlJob), callers);
        Assert.DoesNotContain(callers, c => !IsBackgroundJob(c));
    }

    private static IEnumerable<Type> Callers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.SelectMany(IlCallScan.WithNested).Distinct())
            .Where(r => r.Target.Name == nameof(FactCaller.ForBackgroundRun) && r.Target.DeclaringType == typeof(FactCaller))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct();

    private static bool IsBackgroundJob(Type type) =>
        type.GetInterfaces().Any(i => BackgroundInterfaces.Contains(i.Name, StringComparer.Ordinal));
}

/// <summary>A request-path type that builds the background caller: the guard must flag it.</summary>
internal sealed class BackgroundCallerControlEndpoint
{
    internal FactCaller Caller() => FactCaller.ForBackgroundRun();
}

/// <summary>A job handler that builds the background caller: the guard must accept it.</summary>
internal sealed class BackgroundCallerControlJob : Sprk.Bff.Api.Services.Jobs.IJobHandler
{
    public string JobType => "control";

    public Task<Sprk.Bff.Api.Services.Jobs.JobOutcome> ProcessAsync(Sprk.Bff.Api.Services.Jobs.JobContract job, CancellationToken ct)
    {
        _ = FactCaller.ForBackgroundRun();
        return Task.FromResult(Sprk.Bff.Api.Services.Jobs.JobOutcome.Success(job.JobId, JobType, TimeSpan.Zero));
    }
}
