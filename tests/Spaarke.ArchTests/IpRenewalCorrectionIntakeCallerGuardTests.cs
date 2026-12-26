using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405ad: who may call <see cref="IpRenewalCorrectionIntake"/> and <see cref="RenewalMistakeStatements"/>. Both read as the
/// application; the access check of the person who stated a mistake or recorded a true outcome is IP's own, before its gateway raises. Read from the COMPILED IL
/// (<see cref="IlCallScan"/>), as <see cref="IpRenewalCompletionIntakeCallerGuardTests"/> does for the other raises.
/// <list type="bullet">
/// <item><b>The raise</b> (<see cref="IpRenewalCorrectionIntake.RaiseAsync"/>): IP's gateway to the engine. The slice that wires it adds the call; until then the
/// pin only says that nobody else calls it.</item>
/// <item><b>Making the Task again</b> (<see cref="IpRenewalCorrectionIntake.MakeAgainAsync"/>): nobody yet. The daily check of the periods adds itself here.</item>
/// <item><b>The question whether a period is stated as closed by mistake</b> (rule 14a): the close route, the handler of a paid period, and the two intakes. A
/// caller that is gone fails here too: a path that relies on a final outcome asks first.</item>
/// </list>
/// Not visible to a scan: reflection, or a call assembled at run time. Enforced by: this guard (CI and the Stop hook), with must-fire controls (a call, a method
/// group, a lambda) and a must-not-fire control (a name only).
/// </summary>
public sealed class IpRenewalCorrectionIntakeCallerGuardTests
{
    /// <summary>The member, the only outermost types that may reference it, and whether each of them must.</summary>
    private static readonly (Type Target, string Member, Type[] Allowed, bool Armed)[] Pinned =
    [
        (typeof(IpRenewalCorrectionIntake), nameof(IpRenewalCorrectionIntake.RaiseAsync), [typeof(RulesEngineIpGateway)], false),
        (typeof(IpRenewalCorrectionIntake), nameof(IpRenewalCorrectionIntake.MakeAgainAsync), [], true),
        (typeof(RenewalMistakeStatements), nameof(RenewalMistakeStatements.OfPeriodAsync),
            [typeof(ClosureService), typeof(RaiseRenewalHandler), typeof(IpRenewalCompletionIntake)], true),
        (typeof(RenewalMistakeStatements), nameof(RenewalMistakeStatements.OfStatementAsync), [typeof(ClosureService)], true),
        (typeof(RenewalMistakeStatements), nameof(RenewalMistakeStatements.ReadAsync), [typeof(IpRenewalCorrectionIntake)], true),
    ];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    /// <summary>Every reference in <paramref name="types"/> to a pinned member, by the outermost type it is written in. The target's own do not count.</summary>
    private static HashSet<(Type Caller, Type Target, string Member)> Found(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .Where(r => Pinned.Any(p => p.Target == r.Target.DeclaringType && p.Member == r.Target.Name))
            .Select(r => (Caller: IlCallScan.Outermost(r.Caller), Target: r.Target.DeclaringType!, Member: r.Target.Name))
            .Where(f => f.Caller != f.Target)
            .ToHashSet();

    [Fact(DisplayName = "405ad: the correction raise, the Task made again and the question whether a period is stated as closed by mistake have their named callers only, and each path that relies on a final outcome asks")]
    public void OnlyNamedCallers()
    {
        var found = Found(BffTypes.Value);

        var outside = found.Where(f => !Pinned.Single(p => p.Target == f.Target && p.Member == f.Member).Allowed.Contains(f.Caller)).ToArray();
        Assert.True(outside.Length == 0,
            "These read as the application. Name the caller here with the slice that needs it, after its right was looked at. Found:\n"
            + string.Join("\n", outside.Select(f => $"{f.Caller.FullName} -> {f.Target.Name}.{f.Member}")));
        foreach (var (target, member, allowed, _) in Pinned.Where(p => p.Armed))
        {
            foreach (var caller in allowed)
                Assert.Contains((caller, target, member), found);
        }

        // A call through an interface or a subclass would not name the member: there is none.
        foreach (var target in Pinned.Select(p => p.Target).Distinct())
        {
            Assert.True(target.IsSealed);
            Assert.Empty(target.GetInterfaces());
        }
    }

    [Fact(DisplayName = "405ad guard controls: a call, a method group and a lambda fire for every pinned member; naming one does not")]
    public void Detector_MustFireAndMustNotFire()
    {
        var fired = Found(IlCallScan.WithNested(typeof(CorrectionIntakeControlOutsider)));

        foreach (var (target, member, _, _) in Pinned)
            Assert.Contains((typeof(CorrectionIntakeControlOutsider), target, member), fired);
        Assert.Empty(Found(IlCallScan.WithNested(typeof(CorrectionIntakeControlNameOnly))));
    }
}

/// <summary>MUST FIRE for every pinned member: a class that is not listed. The raise in a lambda, one question as a method group.</summary>
internal static class CorrectionIntakeControlOutsider
{
    internal static async Task<object?[]> Run(IpRenewalCorrectionIntake intake, RenewalMistakeStatements statements, IpClosedByMistakeRaise raise)
    {
        Func<Task<IpRenewalCorrectionResult>> later = () => intake.RaiseAsync(raise, "c", CancellationToken.None);
        Func<Guid, int, CancellationToken, Task<RenewalMistake>> question = statements.OfPeriodAsync;
        return
        [
            later,
            question,
            await intake.MakeAgainAsync(Guid.Empty, 1, Guid.Empty, "c", CancellationToken.None),
            await statements.OfStatementAsync(Guid.Empty, Guid.Empty, CancellationToken.None),
            await statements.ReadAsync(Guid.Empty, CancellationToken.None),
        ];
    }
}

/// <summary>MUST NOT FIRE: only names the members.</summary>
internal static class CorrectionIntakeControlNameOnly
{
    internal static string Name() => nameof(IpRenewalCorrectionIntake.RaiseAsync) + nameof(IpRenewalCorrectionIntake.MakeAgainAsync)
                                     + nameof(RenewalMistakeStatements.OfPeriodAsync) + nameof(RenewalMistakeStatements.OfStatementAsync) + nameof(RenewalMistakeStatements.ReadAsync);
}
