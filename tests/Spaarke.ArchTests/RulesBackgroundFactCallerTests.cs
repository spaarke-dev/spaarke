using Mono.Cecil;
using Sprk.Bff.Api.Services.Rules.Facts;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 401 (review R4a-6): only a background job type (a type that implements the job-handler or the scheduled-job contract) asks the
/// fact resolver for the managed-identity caller, <see cref="FactCaller.ForBackgroundRun"/>. That caller reads a walled right, so a
/// request-path type (an endpoint, a service a user calls) that built one would read facts the signed-in user cannot. A request path asks
/// as <see cref="FactCaller.ForUser"/>. An exception is named by full method signature (<see cref="NamedCallers"/>), under a uac-r2 ruling;
/// today there is none.
/// </summary>
/// <remarks>
/// <para><b>How.</b> The compiled IL of every type of <c>Sprk.Bff.Api</c> (<see cref="IlCallScan"/>, so a call inside an async state
/// machine counts for its declaring type): each type that references <c>FactCaller.ForBackgroundRun</c> must be, or be nested in, a type
/// that implements the job-handler or the scheduled-job contract. The fact caller's own file is the definition and is exempt.</para>
/// <para><b>Named callers.</b> None: the one there was (the closure's "is this period paid?", task 405b) reads IP's own row of the period instead
/// (uac-r2, 2026-12-22, item 3). A new one is a uac-r2 review item: a request-path method that asks one yes-or-no question after its caller's own access
/// check, and lets only a code out. A second method of the same type is a violation like any other.</para>
/// <para><b>Enforced by this test.</b> Must-fire controls (an endpoint-shaped type that calls it; another method, an overload and a lambda in a type
/// with a named caller) and must-not-fire controls (a job handler that calls it; the named caller itself).</para>
/// <para><b>Not covered:</b> a call through reflection or a delegate, and a job handler that hands its caller to a request-path type.</para>
/// </remarks>
public sealed class RulesBackgroundFactCallerTests
{
    private static readonly string[] BackgroundInterfaces = ["IJobHandler", "IScheduledJob"];

    /// <summary>The request-path methods allowed to ask, each under uac-r2 review. None today.</summary>
    internal static readonly IReadOnlySet<MemberSig> NamedCallers = new HashSet<MemberSig>();

    [Fact(DisplayName = "Task 401 (R4a-6): only job handlers and scheduled jobs call FactCaller.ForBackgroundRun")]
    public void OnlyBackgroundJobTypesBuildTheBackgroundCaller()
    {
        var types = typeof(FactCaller).Assembly.GetTypes();
        var callers = Callers(types).ToList();

        Assert.True(callers.Any(c => c.Name == "EvaluateActionJobHandler"), "the scan did not see the evaluation job call; the guard is vacuous");
        using var module = ModuleDefinition.ReadModule(typeof(FactCaller).Assembly.Location);
        var violations = Violations(module, callers.Where(c => !IsBackgroundJob(c)), NamedCallers);
        Assert.True(violations.Count == 0,
            "FactCaller.ForBackgroundRun reads walled rights as the BFF identity: only an IJobHandler, an IScheduledJob or a method in NamedCallers may call it. Found in: "
            + string.Join(", ", violations));
        Assert.All(NamedCallers, named => Assert.Contains(named.ToString(), References(module).Where(IsAsk).Select(r => r.Source))); // no stale entry
    }

    [Fact(DisplayName = "Task 405b (uac-r2 ruling 3): a named caller passes; another method, an overload and a lambda of the same type fire")]
    public void OnlyTheNamedMethodPasses()
    {
        using var module = ModuleDefinition.ReadModule(typeof(BackgroundCallerControlNamed).Assembly.Location);
        const string type = "Spaarke.ArchTests.BackgroundCallerControlNamed";
        var named = Sig(type, nameof(BackgroundCallerControlNamed.Named), "System.Guid");

        var violations = Violations(module, [typeof(BackgroundCallerControlNamed)], new HashSet<MemberSig> { named });

        Assert.DoesNotContain(named.ToString(), violations);
        Assert.Equal(
            new[]
            {
                Sig(type, nameof(BackgroundCallerControlNamed.InALambda)).ToString(),
                Sig(type, nameof(BackgroundCallerControlNamed.Named), "System.String").ToString(),
                Sig(type, nameof(BackgroundCallerControlNamed.Other)).ToString(),
            }.Order(StringComparer.Ordinal),
            violations.Order(StringComparer.Ordinal));
    }

    /// <summary>The methods of <paramref name="types"/> that build the background caller and are not in <paramref name="named"/>, by full signature.</summary>
    private static List<string> Violations(ModuleDefinition module, IEnumerable<Type> types, IReadOnlySet<MemberSig> named)
    {
        var outer = types.Select(t => t.FullName!).ToHashSet(StringComparer.Ordinal);
        var allowed = named.Select(n => n.ToString()).ToHashSet(StringComparer.Ordinal);
        var asks = References(module).Where(r => outer.Contains(r.Outer) && IsAsk(r)).ToList();
        var unseen = outer.Except(asks.Select(r => r.Outer), StringComparer.Ordinal); // the two scans must agree; a type only one sees is reported
        return asks.Select(r => r.Source).Where(s => !allowed.Contains(s)).Concat(unseen).Distinct(StringComparer.Ordinal).ToList();
    }

    private static bool IsAsk(Reference r) => r.TargetType == typeof(FactCaller).FullName && r.TargetName == nameof(FactCaller.ForBackgroundRun);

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

/// <summary>A type with one named caller: every other method that builds the background caller must be flagged.</summary>
internal sealed class BackgroundCallerControlNamed
{
    internal async Task<FactCaller> Named(Guid id)
    {
        await Task.Yield();
        return id == Guid.Empty ? FactCaller.ForBackgroundRun() : FactCaller.ForBackgroundRun();
    }

    internal FactCaller Named(string id) => id.Length == 0 ? FactCaller.ForBackgroundRun() : FactCaller.ForBackgroundRun();

    internal FactCaller Other() => FactCaller.ForBackgroundRun();

    internal Func<FactCaller> InALambda() => () => FactCaller.ForBackgroundRun();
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
