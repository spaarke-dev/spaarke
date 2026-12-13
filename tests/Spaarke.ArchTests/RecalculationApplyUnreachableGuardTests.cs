using System.Reflection;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 413a-4 (uac-r2 pass 1 on 413a-3, known limits K1, K2 and K4; pass 2 F4): recalculation apply
/// (<see cref="RecalculationService.ApplyAsync"/>) and rollback (<see cref="RollbackService.RollbackAsync"/>) have no production caller, and
/// must not get one without the preconditions in <see cref="Preconditions"/>. 413a-4 wires compute only (the <c>rules.recalculate</c> job);
/// the approval route that would start an apply or a rollback is 413b's, and the run state the K2 rule needs has no storage yet.
/// </summary>
/// <remarks>
/// <para><b>What is pinned.</b> No method of the BFF assembly references either method (a call, a lambda, a method group). The first caller
/// (413b) ships the preconditions with it and changes this guard in the same change, to "only the job calls them" (K4).</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>RecalculationApplyControl*</c>
/// fixtures below. Enforced by: this guard (ArchTests in CI and the Stop hook) and <c>notes/task-413a-4-wiring.md</c>.</para>
/// </remarks>
public class RecalculationApplyUnreachableGuardTests
{
    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    /// <summary>The preconditions binding on the first production caller of apply or rollback (uac-r2 rulings on 413a-3, 2026-12-11).</summary>
    internal const string Preconditions =
        "The first production caller of RecalculationService.ApplyAsync or RollbackService.RollbackAsync must ship, in the same change: "
        + "K1 the change set only from ChangeSetStore.LoadAsync (never a request body); K2 a run state machine (computed, applied, rolled back) "
        + "that refuses a re-apply after rollback and a rollback of a set never applied; K4 only the rules.recalculate job calls them, after "
        + "413b approval and four-eyes, the caller holding SystemAdmin and the docketing administrator marker; the rollback run id minted on the "
        + "server, never from a request; HeldSecureWaiting ids only in the restricted-team report file, never in a response, the "
        + "sprk_rulesimulation row or a stored count; no item outcome list shown (notes/task-413a-3-compute-apply-rollback.md sections 12-14, "
        + "notes/task-413a-4-wiring.md). Then update this guard.";

    private static readonly MethodInfo Apply = typeof(RecalculationService).GetMethod(nameof(RecalculationService.ApplyAsync), BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("RecalculationService.ApplyAsync is missing.");

    private static readonly MethodInfo Rollback = typeof(RollbackService).GetMethod(nameof(RollbackService.RollbackAsync), BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("RollbackService.RollbackAsync is missing.");

    [Fact(DisplayName = "413a-4 K4: nothing in the BFF calls recalculation apply or rollback (no caller until 413b ships the preconditions)")]
    public void NothingInTheBff_AppliesOrRollsBack()
    {
        var callers = Callers(BffTypes.Value);

        Assert.True(callers.Length == 0, Preconditions + " Callers:\n" + string.Join("\n", callers));
    }

    [Fact(DisplayName = "413a-4 K4 guard controls: a call to apply or rollback fires (directly, in a lambda, as a method group); naming them does not")]
    public void Detector_MustFireAndMustNotFire()
    {
        Type[] fire =
        [
            typeof(RecalculationApplyControlDirectCall), typeof(RecalculationApplyControlLambdaCall), typeof(RecalculationApplyControlMethodGroup),
            typeof(RecalculationApplyControlRollbackCall),
        ];
        foreach (var type in fire)
            Assert.True(Callers(IlCallScan.WithNested(type)).Length > 0, type.Name + " must fire");

        Assert.Empty(Callers(IlCallScan.WithNested(typeof(RecalculationApplyControlNameOnly))));
    }

    private static string[] Callers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.HasSameMetadataDefinitionAs(Apply) || r.Target.HasSameMetadataDefinitionAs(Rollback))
            .Select(r => $"{IlCallScan.Outermost(r.Caller).FullName}.{IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
}

// Compiled control fixtures for RecalculationApplyUnreachableGuardTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: a direct call to apply (inside an async method's state machine).</summary>
internal static class RecalculationApplyControlDirectCall
{
    internal static async Task<object> Run(RecalculationService service, RecalculationChangeSet changeSet) =>
        await service.ApplyAsync(changeSet, null, CancellationToken.None);
}

/// <summary>MUST FIRE: a call to apply inside a lambda.</summary>
internal static class RecalculationApplyControlLambdaCall
{
    internal static Func<Task<RecalculationWriteResult>> Run(RecalculationService service, RecalculationChangeSet changeSet) =>
        () => service.ApplyAsync(changeSet, null, CancellationToken.None);
}

/// <summary>MUST FIRE: apply as a method group.</summary>
internal static class RecalculationApplyControlMethodGroup
{
    internal static Func<RecalculationChangeSet, string?, CancellationToken, Task<RecalculationWriteResult>> Run(RecalculationService service) =>
        service.ApplyAsync;
}

/// <summary>MUST FIRE: a direct call to rollback.</summary>
internal static class RecalculationApplyControlRollbackCall
{
    internal static Task<RecalculationWriteResult> Run(RollbackService service, RecalculationChangeSet changeSet) =>
        service.RollbackAsync(changeSet, Guid.NewGuid(), "c", CancellationToken.None);
}

/// <summary>MUST NOT FIRE: only names them.</summary>
internal static class RecalculationApplyControlNameOnly
{
    internal static string Name() => nameof(RecalculationService.ApplyAsync) + nameof(RollbackService.RollbackAsync);
}
