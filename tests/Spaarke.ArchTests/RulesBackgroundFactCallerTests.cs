using Microsoft.Extensions.Logging;
using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Facts;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 401 (review R4a-6): only a background job type (a type that implements the job-handler or the scheduled-job contract) asks the
/// fact resolver for the managed-identity caller, <see cref="FactCaller.ForBackgroundRun"/>. That caller reads a walled right, so a
/// request-path type (an endpoint, a service a user calls) that built one would read facts the signed-in user cannot. A request path asks
/// as <see cref="FactCaller.ForUser"/>. An exception is named by full method signature (<see cref="NamedCallers"/>), under a uac-r2 ruling;
/// today there are two, and the methods that may call each are pinned too (<see cref="AskersOfTheNamedCaller"/>, <c>IpLapseGuardTests</c>).
/// </summary>
/// <remarks>
/// <para><b>How.</b> The compiled IL of every type of <c>Sprk.Bff.Api</c> (<see cref="IlCallScan"/>, so a call inside an async state
/// machine counts for its declaring type): each type that references <c>FactCaller.ForBackgroundRun</c> must be, or be nested in, a type
/// that implements the job-handler or the scheduled-job contract. The fact caller's own file is the definition and is exempt.</para>
/// <para><b>Named callers.</b> Two. The first (task 405n slice 2c; uac-r2 2026-12-24, item 1): <c>HeldRenewalItem.AskAsync</c> compares what a held renewal item was
/// planned from with what is so now. It takes the verified item and no id of a request, and answers only equal, out of date or not available. The confirmation
/// and the acceptance call it, each after its caller's own access checks, and nothing else does. The second (task 405ah): IP's gateway asks
/// for the last day a renewal period could be paid. It writes nothing and lets out that day with the rule it came from, or a code; its callers, none today, are a closed list in
/// <c>IpLapseGuardTests</c>. A new one is a uac-r2 review item: a request-path method that
/// asks one question after its caller's own access check, and lets only a code out. A second method of the same type is a violation like any other.</para>
/// <para><b>Enforced by this test.</b> Must-fire controls (an endpoint-shaped type that calls it; another method, an overload and a lambda in a type
/// with a named caller) and must-not-fire controls (a job handler that calls it; the named caller itself).</para>
/// <para><b>Not covered:</b> a call through reflection or a delegate, and a job handler that hands its caller to a request-path type.</para>
/// </remarks>
public sealed class RulesBackgroundFactCallerTests
{
    private static readonly string[] BackgroundInterfaces = ["IJobHandler", "IScheduledJob"];

    /// <summary>Task 405n (slice 2c): the comparison of one held renewal item, asked with the verified item.</summary>
    internal static readonly MemberSig AskOfAHeldItem = Sig("Sprk.Bff.Api.Services.Rules.Evaluation.HeldRenewalItem", "AskAsync",
        "Sprk.Bff.Api.Services.Rules.Execution.Core.RenewalRightGuard", "Sprk.Bff.Api.Services.Rules.Execution.VerifiedEngineRow",
        "Sprk.Bff.Api.Services.Rules.Evaluation.HeldItemInputs", "System.String", "System.String", "System.Int32",
        "System.Collections.Generic.IReadOnlyCollection`1<System.Guid>", "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter", "Microsoft.Extensions.Logging.ILogger", "System.Threading.CancellationToken");

    /// <summary>Task 405ah: the last payable day of a renewal period, asked through IP's gateway.</summary>
    internal static readonly MemberSig LastPayableDate = Sig("Sprk.Bff.Api.Services.Ip.Engine.RulesEngineIpGateway", "LastPayableDateAsync",
        "System.Guid", "System.Guid", "System.Int32", "System.Threading.CancellationToken");

    /// <summary>The request-path methods allowed to ask, each under uac-r2 review.</summary>
    internal static readonly IReadOnlySet<MemberSig> NamedCallers = new HashSet<MemberSig> { AskOfAHeldItem, LastPayableDate };

    /// <summary>
    /// The two methods that may call <see cref="AskOfAHeldItem"/> (uac-r2 2026-12-24, item 1): a person confirms a held Task (after the route's Write on the item and
    /// the caller's Read and Write on its source Action) and a person accepts a held date (after the route's Read on the held change and Write on the Task).
    /// </summary>
    internal static readonly IReadOnlySet<MemberSig> AskersOfTheNamedCaller = new HashSet<MemberSig>
    {
        Sig("Sprk.Bff.Api.Services.Rules.Closures.ClosureService", "ConfirmCoreAsync", "System.Guid",
            "Sprk.Bff.Api.Services.Rules.Closures.TaskConfirmRequest", "Sprk.Bff.Api.Services.Rules.Closures.ClosureCaller", "System.Threading.CancellationToken"),
        Sig("Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields.AcceptHeldChangeService", "AcceptAsync",
            "System.Guid", "System.Guid", "System.Guid", "System.String", "System.Threading.CancellationToken"),
    };

    [Fact(DisplayName = "405n (uac-r2 2026-12-24, item 1): exactly the confirmation and the acceptance ask about a held renewal item, pinned by full signature")]
    public void OnlyTheConfirmationAndTheAcceptance_AskAboutAHeldItem()
    {
        using var module = ModuleDefinition.ReadModule(typeof(FactCaller).Assembly.Location);
        var references = References(module);

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, AskOfAHeldItem, AskersOfTheNamedCaller, module);
        problems.AddRange(DeclarationProblems(module, AskOfAHeldItem, "pinned target"));

        Assert.True(problems.Count == 0, "Only the confirmation and the acceptance ask about a held renewal item:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "405n: a third method that asks about a held renewal item fires, as a call, in a lambda and as a method group (must-fire controls)")]
    public void AThirdAsker_Fires()
    {
        using var module = ModuleDefinition.ReadModule(typeof(HeldItemAskControl).Assembly.Location);
        var references = References(module).Where(r => r.Outer == typeof(HeldItemAskControl).FullName).ToList();

        var problems = string.Join("\n", IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, AskOfAHeldItem, AskersOfTheNamedCaller));

        Assert.Contains(nameof(HeldItemAskControl.Call), problems);
        Assert.Contains(nameof(HeldItemAskControl.InALambda), problems);
        Assert.Contains(nameof(HeldItemAskControl.AsAMethodGroup), problems);
        Assert.DoesNotContain(nameof(HeldItemAskControl.NameOnly), problems);
    }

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

/// <summary>Asks about a held renewal item from outside the two pinned methods: every method but <see cref="NameOnly"/> must be flagged. Never run.</summary>
internal static class HeldItemAskControl
{
    internal static Task<HeldRenewalItem> Call(RenewalRightGuard guard, VerifiedEngineRow item, ILogger logger) =>
        HeldRenewalItem.AskAsync(guard, item, default, "R", "period:1/due", 1, [], null, logger, CancellationToken.None);

    internal static Func<Task<HeldRenewalItem>> InALambda(RenewalRightGuard guard, VerifiedEngineRow item, ILogger logger) =>
        () => HeldRenewalItem.AskAsync(guard, item, default, "R", "period:1/due", 1, [], null, logger, CancellationToken.None);

    internal static Func<RenewalRightGuard, VerifiedEngineRow, HeldItemInputs, string, string, int, IReadOnlyCollection<Guid>, IpRenewalDecisionWriter?, ILogger, CancellationToken, Task<HeldRenewalItem>>
        AsAMethodGroup() => HeldRenewalItem.AskAsync;

    internal static string NameOnly() => nameof(HeldRenewalItem.AskAsync);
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
