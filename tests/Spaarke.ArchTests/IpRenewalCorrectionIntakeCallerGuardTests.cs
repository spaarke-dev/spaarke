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
/// <item><b>Each place of the close route that asks it</b>, counted by the method it is written in: one of several that is gone fails here, and so does a new one
/// until it is listed. The route asks through two methods of its own, whose callers are counted too.</item>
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
            // The renewal check (task 405l) asks it reading only, no decision: a period stated as closed by mistake is left out of its report. It closes, raises and writes nothing.
            [typeof(ClosureService), typeof(RaiseRenewalHandler), typeof(IpRenewalCompletionIntake), typeof(Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReader)], true),
        (typeof(RenewalMistakeStatements), nameof(RenewalMistakeStatements.OfStatementAsync), [typeof(ClosureService)], true),
        (typeof(RenewalMistakeStatements), nameof(RenewalMistakeStatements.ReadAsync), [typeof(IpRenewalCorrectionIntake)], true),
    ];

    private const string OfPeriod = nameof(RenewalMistakeStatements) + "." + nameof(RenewalMistakeStatements.OfPeriodAsync);
    private const string OfStatement = nameof(RenewalMistakeStatements) + "." + nameof(RenewalMistakeStatements.OfStatementAsync);
    private const string Refusal = nameof(ClosureService) + ".MistakeRefusalAsync";
    private const string RefusalWhileOff = nameof(ClosureService) + ".MistakeRefusalWhileOffAsync";
    private const string AfterClose = nameof(ClosureService) + ".StatedAfterCloseAsync";

    /// <summary>Every place in <see cref="ClosureService"/> that asks: the method it is written in, what it calls, and how often.</summary>
    private static readonly (string Method, string Asks, int Times)[] CloseRoutePlaces =
    [
        ("MistakeRefusalAsync", OfPeriod, 1),
        ("StatedAfterCloseAsync", OfPeriod, 1),
        ("WaitsAsync", OfStatement, 1),
        ("MistakeRefusalWhileOffAsync", Refusal, 1),
        ("AbandonedRefusalAsync", Refusal, 1),
        ("BeginRenewalAsync", Refusal, 1),
        ("BeginRenewalAsync", RefusalWhileOff, 1),
        ("ResumeRenewalAsync", Refusal, 2),
        ("ResumeRenewalAsync", RefusalWhileOff, 1),
        ("FinishRenewalAsync", AfterClose, 2),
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

    /// <summary>The places in <paramref name="type"/> that call one of <paramref name="questions"/>, each with its number of calls.</summary>
    private static (string Method, string Asks, int Times)[] PlacesOf(Type type, IReadOnlyCollection<string> questions) =>
        IlCallScan.MethodReferences(IlCallScan.WithNested(type))
            .Select(r => (Method: IlCallScan.SourceMethodName(r.Caller, r.CallerMethod), Asks: $"{r.Target.DeclaringType?.Name}.{r.Target.Name}"))
            .Where(p => questions.Contains(p.Asks))
            .GroupBy(p => p).Select(g => (g.Key.Method, g.Key.Asks, g.Count()))
            .OrderBy(p => p.Method, StringComparer.Ordinal).ThenBy(p => p.Asks, StringComparer.Ordinal).ToArray();

    private static string[] DifferenceOf(IEnumerable<(string Method, string Asks, int Times)> listed, IEnumerable<(string Method, string Asks, int Times)> found) =>
        listed.Except(found).Select(p => $"listed and not there: {p}").Concat(found.Except(listed).Select(p => $"there and not listed: {p}")).ToArray();

    [Fact(DisplayName = "405ad: every place of the close route that asks whether a period is stated as closed by mistake is counted: none is gone, and none is new without being listed")]
    public void EachPlaceOfTheCloseRouteAsks()
    {
        var difference = DifferenceOf(CloseRoutePlaces, PlacesOf(typeof(ClosureService), [OfPeriod, OfStatement, Refusal, RefusalWhileOff, AfterClose]));

        Assert.True(difference.Length == 0,
            "A close that relies on a final outcome asks first whether the period is stated as closed by mistake. A place that moved is changed in the list; one that is gone is "
            + "put back. Differences:\n" + string.Join("\n", difference));
    }

    [Fact(DisplayName = "405ad guard controls: one of two calls in one method that is gone fires, as does a place that is gone, one more call and a new place; the places as they are do not")]
    public void Places_MustFireAndMustNotFire()
    {
        string[] question = [$"{nameof(CloseRouteControlPlaces)}.{nameof(CloseRouteControlPlaces.Asks)}"];
        (string, string, int)[] listed = [(nameof(CloseRouteControlPlaces.Twice), question[0], 2), (nameof(CloseRouteControlPlaces.Once), question[0], 1)];

        Assert.Empty(DifferenceOf(listed, PlacesOf(typeof(CloseRouteControlPlaces), question)));
        Assert.Equal(2, DifferenceOf(listed, PlacesOf(typeof(CloseRouteControlOneGone), [$"{nameof(CloseRouteControlOneGone)}.{nameof(CloseRouteControlOneGone.Asks)}"])
            .Select(p => (p.Method, question[0], p.Times))).Length);
        Assert.Single(DifferenceOf([.. listed, ("Gone", question[0], 1)], PlacesOf(typeof(CloseRouteControlPlaces), question)));
        Assert.Single(DifferenceOf(listed[..1], PlacesOf(typeof(CloseRouteControlPlaces), question)));
        Assert.Equal(2, DifferenceOf([(nameof(CloseRouteControlPlaces.Twice), question[0], 1), listed[1]], PlacesOf(typeof(CloseRouteControlPlaces), question)).Length);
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

/// <summary>MUST NOT FIRE: every place asks as often as it is listed. Naming the question is no place.</summary>
internal static class CloseRouteControlPlaces
{
    internal static Task<bool> Asks() => Task.FromResult(true);

    internal static async Task<bool> Twice(bool first) => first ? await Asks() : !await Asks();

    internal static async Task<bool> Once() => await Asks();

    internal static string Named() => nameof(Asks);
}

/// <summary>MUST FIRE: as <see cref="CloseRouteControlPlaces"/>, with one of the two calls of <see cref="Twice"/> gone.</summary>
internal static class CloseRouteControlOneGone
{
    internal static Task<bool> Asks() => Task.FromResult(true);

    internal static async Task<bool> Twice(bool first) => !first || await Asks();

    internal static async Task<bool> Once() => await Asks();
}

/// <summary>MUST NOT FIRE: only names the members.</summary>
internal static class CorrectionIntakeControlNameOnly
{
    internal static string Name() => nameof(IpRenewalCorrectionIntake.RaiseAsync) + nameof(IpRenewalCorrectionIntake.MakeAgainAsync)
                                     + nameof(RenewalMistakeStatements.OfPeriodAsync) + nameof(RenewalMistakeStatements.OfStatementAsync) + nameof(RenewalMistakeStatements.ReadAsync);
}
