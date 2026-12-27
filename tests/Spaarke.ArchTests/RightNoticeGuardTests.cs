using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405d: who may make or end a notice on a right (<see cref="RightNotice"/>), and which kinds there are. Each caller is named
/// here with the slice that adds it, so a notice never appears from a place that was not looked at: its caller proves the right it names, decides whether
/// the notice is still wanted, and gives the kind its texts and its close rule.
/// </summary>
/// <remarks>
/// <para><b>Closed lists.</b> The slice that adds a caller or a kind adds it here, with its reason. Task 405ad: the correction Task of a renewal period that is
/// stated as closed by mistake. <see cref="IpRenewalCorrectionIntake"/> makes it and ends it; its right is the raise's, whose renewal id must be IP's own id of
/// that right and period, and whose statement IP's reader has in force. <see cref="IpRenewalCompletionIntake"/> ends it at a lapse that IP's row shows.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>RightNoticeControl*</c> fixtures; that the scan
/// reaches the server's own code is shown by the entries that must be found.</para>
/// <para>Enforced by: this guard (ArchTests in CI and the Stop hook); the behaviour is in <c>RightNoticeTests</c>.</para>
/// </remarks>
public class RightNoticeGuardTests
{
    /// <summary>What is pinned: the member, and the only outermost types that may reference it.</summary>
    private static readonly (Type Target, string Member, Type[] Allowed)[] Pinned =
    [
        (typeof(RightNotice), nameof(RightNotice.MakeAsync), [typeof(IpRenewalCorrectionIntake)]),
        (typeof(RightNotice), nameof(RightNotice.EndAsync), [typeof(IpRenewalCorrectionIntake), typeof(IpRenewalCompletionIntake)]),
        // Who names the right of a notice.
        (typeof(RightNoticeRequest), ".ctor", [typeof(IpRenewalCorrectionIntake)]),
        (typeof(RightNoticeRequest), "set_" + nameof(RightNoticeRequest.RightId), []),
        // The writer's end without a person is this class's alone.
        (typeof(EngineEventWriter), nameof(EngineEventWriter.EndNoticeAsync), [typeof(RightNotice)]),
        (typeof(EngineEventNoticeEnd), ".ctor", [typeof(RightNotice)]),
        // People whose access to the right was checked replace the engine's normal order: only this class checks it.
        (typeof(EngineEventCreate), "set_" + nameof(EngineEventCreate.Assignees), [typeof(RightNotice)]),
        // A kind is declared in the list and nowhere else.
        (typeof(RightNoticeKind), ".ctor", [typeof(RightNoticeKinds)]),
        (typeof(RightNoticeKinds), ".ctor", [typeof(RightNoticeKinds)]),
        // The seams of the tests: production has the declared kinds and the release in force.
        (typeof(RightNotice), "set_" + nameof(RightNotice.Kinds), []),
        (typeof(RightNotice), "set_" + nameof(RightNotice.ReleaseSource), []),
        (typeof(RightNotice), "set_" + nameof(RightNotice.AfterWriteLimit), []),
        (typeof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService), "set_" + nameof(Sprk.Bff.Api.Services.Rules.Closures.ClosureService.NoticeKinds), []),
    ];

    /// <summary>The rule keys production declares.</summary>
    private static readonly string[] DeclaredRuleKeys = ["SYS.NOTICE.RENEWAL-CLOSED-BY-MISTAKE"];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    [Fact(DisplayName = "405d: a notice on a right is made and ended by its named callers only, and only RightNotice ends one through the writer or gives a create its people")]
    public void OnlyNamedCallers()
    {
        var found = Found(BffTypes.Value);

        var outside = found.Where(f => !Pinned.Single(p => p.Target == f.Target && p.Member == f.Member).Allowed.Contains(f.Caller)).ToArray();
        Assert.True(outside.Length == 0,
            "A notice on a right has named callers only: add the caller here with the slice that needs it, after its right, its \"still wanted\" check and its close "
            + "rule were looked at. Found:\n" + string.Join("\n", outside.Select(f => $"{f.Caller.FullName} -> {f.Target.Name}.{f.Member}")));

        // Armed, and not stale: every allowed caller is found.
        foreach (var (target, member, allowed) in Pinned)
        {
            foreach (var caller in allowed)
                Assert.Contains((caller, target, member), found);
        }
    }

    [Fact(DisplayName = "405d: the declared kinds of notice are exactly the reviewed ones")]
    public void TheDeclaredKinds() => Assert.Equal(DeclaredRuleKeys, RightNoticeKinds.Declared.RuleKeys.Order(StringComparer.Ordinal));

    [Fact(DisplayName = "405d guard controls: each pinned member fires from any other class, a lambda and a method group included; naming one does not")]
    public void Detector_MustFireAndMustNotFire()
    {
        var fired = Found(IlCallScan.WithNested(typeof(RightNoticeControlOutsider)));

        foreach (var (target, member, _) in Pinned)
            Assert.Contains((typeof(RightNoticeControlOutsider), target, member), fired);
        Assert.Contains((typeof(RightNoticeControlLambda), typeof(RightNotice), nameof(RightNotice.MakeAsync)), Found(IlCallScan.WithNested(typeof(RightNoticeControlLambda))));
        Assert.Contains((typeof(RightNoticeControlMethodGroup), typeof(RightNotice), nameof(RightNotice.EndAsync)), Found(IlCallScan.WithNested(typeof(RightNoticeControlMethodGroup))));
        Assert.Empty(Found(IlCallScan.WithNested(typeof(RightNoticeControlNameOnly))));
    }

    /// <summary>Every reference in <paramref name="types"/> to a pinned member, by the outermost type it is written in. The target's own members do not count.</summary>
    private static HashSet<(Type Caller, Type Target, string Member)> Found(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => Pinned.Any(p => p.Target == r.Target.DeclaringType && p.Member == r.Target.Name))
            .Select(r => (Caller: IlCallScan.Outermost(r.Caller), Target: r.Target.DeclaringType!, Member: r.Target.Name))
            // A record's own copy constructor and clone are not a construction by somebody.
            .Where(f => f.Caller != f.Target || !IsRecord(f.Target))
            .ToHashSet();

    private static bool IsRecord(Type type) => type.GetMethod("<Clone>$") is not null;
}

/// <summary>MUST FIRE for every pinned member: a class that is not listed.</summary>
internal static class RightNoticeControlOutsider
{
    internal static async Task<object?[]> Run(
        RightNotice notice, EngineEventWriter writer, EngineRunRoute route, RightNoticeRequest request, RightNoticeEnd end, EngineEventCreate create,
        RightNoticeCloseRule rule, IServiceProvider services, Func<RightNotice> another)
    {
        var kind = new RightNoticeKind("k", "k", "n", "d", rule);
        return
        [
            await notice.MakeAsync(route, request with { RightId = Guid.NewGuid() }, CancellationToken.None),
            await notice.EndAsync(end, CancellationToken.None),
            new RightNoticeRequest(Guid.NewGuid(), Guid.NewGuid(), kind, "s", _ => Task.FromResult(true)),
            await writer.EndNoticeAsync(route,
                new EngineEventNoticeEnd(Guid.NewGuid(), kind, Guid.NewGuid(), ContentCompletionOutcome.Completed, "r", default, 1), new RightNoticeKinds(kind), CancellationToken.None),
            create with { Assignees = new Dictionary<TaskAssigneeSlot, Guid>() },
            new RightNotice(null!, null!, writer, null!, null!, null!, null!) { Kinds = new RightNoticeKinds(), ReleaseSource = null, AfterWriteLimit = default },
            new Sprk.Bff.Api.Services.Rules.Closures.ClosureService(null!, writer, null!, null!, services, null!) { NoticeKinds = new RightNoticeKinds() },
            another,
        ];
    }
}

/// <summary>MUST FIRE: the call is in a lambda.</summary>
internal static class RightNoticeControlLambda
{
    internal static Func<Task<RightNoticeResult>> Run(RightNotice notice, EngineRunRoute route, RightNoticeRequest request) =>
        () => notice.MakeAsync(route, request, CancellationToken.None);
}

/// <summary>MUST FIRE: the member is handed on as a method group.</summary>
internal static class RightNoticeControlMethodGroup
{
    internal static Func<RightNoticeEnd, CancellationToken, Task<EngineEventWriteResult>> Run(RightNotice notice) => notice.EndAsync;
}

/// <summary>MUST NOT FIRE: only names the members.</summary>
internal static class RightNoticeControlNameOnly
{
    internal static string Name() => nameof(RightNotice.MakeAsync) + nameof(RightNotice.EndAsync) + nameof(EngineEventWriter.EndNoticeAsync) + nameof(EngineEventCreate.Assignees);
}
