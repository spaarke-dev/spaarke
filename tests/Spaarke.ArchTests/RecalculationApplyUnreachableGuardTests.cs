using System.Reflection;
using Sprk.Bff.Api.Services.Rules.Facts;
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
/// <para><b>The rollback's preview</b> (task 405n: <see cref="RollbackService.PreviewAsync"/>) is pinned with them. It writes nothing, but it reads the facts as
/// the background run and its result names rows, so its first caller is the same job, never a route.</para>
/// <para><b>The retry code</b> (task 405n: <see cref="RecalculationWriteResult.RetryCode"/>). An apply, a rollback or a preview answers a normal result also when
/// an item could not be decided now (another writer has the right's lease, or a fact could not be read), and says so in that code only. So the method that calls
/// one must read the code there and use it: <see cref="CallersThatIgnoreTheRetryCode"/> fails for one that does not read it, or reads it and throws the value
/// away. That it then runs the whole call again is for that task's own tests. The rule stays when the first caller is allowed.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> and <see cref="RetryCodeDetector_MustFireAndMustNotFire"/> run the same detectors over the
/// <c>RecalculationApplyControl*</c> fixtures below. Enforced by: this guard (ArchTests in CI and the Stop hook) and <c>notes/task-413a-4-wiring.md</c>.</para>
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
        + "sprk_rulesimulation row or a stored count; no item outcome list shown; the caller reads RecalculationWriteResult.RetryCode where it calls and, when it "
        + "is set, has the job run the whole call again, never reports the run as done (task 405n) (notes/task-413a-3-compute-apply-rollback.md sections 12-14, "
        + "notes/task-413a-4-wiring.md). Then update this guard.";

    private static readonly MethodInfo Apply = typeof(RecalculationService).GetMethod(nameof(RecalculationService.ApplyAsync), BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("RecalculationService.ApplyAsync is missing.");

    private static readonly MethodInfo Rollback = typeof(RollbackService).GetMethod(nameof(RollbackService.RollbackAsync), BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("RollbackService.RollbackAsync is missing.");

    private static readonly MethodInfo Preview = typeof(RollbackService).GetMethod(nameof(RollbackService.PreviewAsync), BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("RollbackService.PreviewAsync is missing.");

    private static readonly MethodInfo RetryCode = typeof(RecalculationWriteResult).GetProperty(nameof(RecalculationWriteResult.RetryCode), BindingFlags.Instance | BindingFlags.NonPublic)?.GetMethod
        ?? throw new InvalidOperationException("RecalculationWriteResult.RetryCode is missing.");

    [Fact(DisplayName = "413a-4 K4: nothing in the BFF calls recalculation apply, rollback or the rollback's preview (no caller until 413b ships the preconditions)")]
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
            typeof(RecalculationApplyControlRollbackCall), typeof(RecalculationApplyControlPreviewCall),
        ];
        foreach (var type in fire)
            Assert.True(Callers(IlCallScan.WithNested(type)).Length > 0, type.Name + " must fire");

        Assert.Empty(Callers(IlCallScan.WithNested(typeof(RecalculationApplyControlNameOnly))));
    }

    [Fact(DisplayName = "405n: every method that calls recalculation apply, rollback or the rollback's preview reads the result's RetryCode there and uses it (binding on the first caller, task 413b)")]
    public void EveryCaller_ActsOnTheRetryCode()
    {
        var ignoring = CallersThatIgnoreTheRetryCode(BffTypes.Value);

        Assert.True(ignoring.Length == 0,
            "RecalculationWriteResult.RetryCode is set when an item could not be decided now: the job must run the whole call again. Read it in the method that calls, "
            + "and use it. Ignored by:\n" + string.Join("\n", ignoring));
    }

    [Fact(DisplayName = "405n retry code controls: a caller that never reads it fires, for apply, rollback and preview, in a lambda and as a method group; so does one that throws the value away or reads it in another method; one that acts on it does not")]
    public void RetryCodeDetector_MustFireAndMustNotFire()
    {
        Type[] fire =
        [
            typeof(RecalculationApplyControlDirectCall), typeof(RecalculationApplyControlLambdaCall), typeof(RecalculationApplyControlMethodGroup),
            typeof(RecalculationApplyControlRollbackCall), typeof(RecalculationApplyControlPreviewCall), typeof(RecalculationApplyControlRetryCodeDiscarded),
            typeof(RecalculationApplyControlRetryCodeElsewhere),
        ];
        foreach (var type in fire)
            Assert.True(CallersThatIgnoreTheRetryCode(IlCallScan.WithNested(type)).Length > 0, type.Name + " must fire");

        Assert.NotEmpty(Callers(IlCallScan.WithNested(typeof(RecalculationApplyControlRetryCodeUsed))));
        Assert.Empty(CallersThatIgnoreTheRetryCode(IlCallScan.WithNested(typeof(RecalculationApplyControlRetryCodeUsed))));
        Assert.Empty(CallersThatIgnoreTheRetryCode(IlCallScan.WithNested(typeof(RecalculationApplyControlNameOnly))));
    }

    /// <summary>The callers whose own body (an async method's state machine is its body) has no read of the retry code whose value is used.</summary>
    private static string[] CallersThatIgnoreTheRetryCode(IEnumerable<Type> types)
    {
        var scanned = types.ToList();
        var acting = scanned.SelectMany(type => IlCallScan.DeclaredBodies(type).Where(UsesTheRetryCode).Select(body => NameOf(type, body))).ToHashSet(StringComparer.Ordinal);
        return Callers(scanned).Where(caller => !acting.Contains(caller)).ToArray();
    }

    private static bool UsesTheRetryCode(MethodBase body)
    {
        var instructions = IlCallScan.Instructions(body);
        return instructions.Where((instruction, at) => instruction.OpCode.OperandType == System.Reflection.Emit.OperandType.InlineMethod
                                                       && IlCallScan.Resolve(body, instruction.Operand, (module, token, onType, onMethod) => module.ResolveMethod(token, onType, onMethod)) is { } target
                                                       && target.HasSameMetadataDefinitionAs(RetryCode)
                                                       && instructions.Skip(at + 1).First(next => next.OpCode != System.Reflection.Emit.OpCodes.Nop).OpCode != System.Reflection.Emit.OpCodes.Pop).Any();
    }

    private static string NameOf(Type caller, MethodBase body) => $"{IlCallScan.Outermost(caller).FullName}.{IlCallScan.SourceMethodName(caller, body)}";

    private static string[] Callers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.HasSameMetadataDefinitionAs(Apply) || r.Target.HasSameMetadataDefinitionAs(Rollback) || r.Target.HasSameMetadataDefinitionAs(Preview))
            .Select(r => NameOf(r.Caller, r.CallerMethod))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
}

// Compiled control fixtures for RecalculationApplyUnreachableGuardTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: a direct call to apply (inside an async method's state machine).</summary>
internal static class RecalculationApplyControlDirectCall
{
    internal static async Task<object> Run(RecalculationService service, RecalculationChangeSet changeSet) =>
        await service.ApplyAsync(changeSet, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
}

/// <summary>MUST FIRE: a call to apply inside a lambda.</summary>
internal static class RecalculationApplyControlLambdaCall
{
    internal static Func<Task<RecalculationWriteResult>> Run(RecalculationService service, RecalculationChangeSet changeSet) =>
        () => service.ApplyAsync(changeSet, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
}

/// <summary>MUST FIRE: apply as a method group.</summary>
internal static class RecalculationApplyControlMethodGroup
{
    internal static Func<RecalculationChangeSet, FactCaller, string?, CancellationToken, Task<RecalculationWriteResult>> Run(RecalculationService service) =>
        service.ApplyAsync;
}

/// <summary>MUST FIRE: a direct call to rollback.</summary>
internal static class RecalculationApplyControlRollbackCall
{
    internal static Task<RecalculationWriteResult> Run(RollbackService service, RecalculationChangeSet changeSet) =>
        service.RollbackAsync(changeSet, Guid.NewGuid(), FactCaller.ForBackgroundRun(), "c", CancellationToken.None);
}

/// <summary>MUST FIRE: a direct call to the rollback's preview.</summary>
internal static class RecalculationApplyControlPreviewCall
{
    internal static Task<RecalculationWriteResult> Run(RollbackService service, RecalculationChangeSet changeSet) =>
        service.PreviewAsync(changeSet, FactCaller.ForBackgroundRun(), CancellationToken.None);
}

/// <summary>MUST FIRE for the retry code: it is read and thrown away.</summary>
internal static class RecalculationApplyControlRetryCodeDiscarded
{
    internal static async Task<int> Run(RecalculationService service, RecalculationChangeSet changeSet)
    {
        var result = await service.ApplyAsync(changeSet, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        _ = result.RetryCode;
        return result.Items.Count;
    }
}

/// <summary>MUST FIRE for the retry code: the method that calls does not read it, another one of the class does.</summary>
internal static class RecalculationApplyControlRetryCodeElsewhere
{
    internal static async Task<int> Run(RollbackService service, RecalculationChangeSet changeSet) =>
        (await service.RollbackAsync(changeSet, Guid.NewGuid(), FactCaller.ForBackgroundRun(), "c", CancellationToken.None)).Items.Count;

    internal static bool Other(RecalculationWriteResult result) => result.RetryCode is not null;
}

/// <summary>MUST NOT FIRE for the retry code: the method that calls decides on it.</summary>
internal static class RecalculationApplyControlRetryCodeUsed
{
    internal static async Task<int> Run(RecalculationService service, RecalculationChangeSet changeSet)
    {
        var result = await service.ApplyAsync(changeSet, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        if (result.RetryCode is { } code)
            throw new InvalidOperationException(code);
        return result.Items.Count;
    }
}

/// <summary>MUST NOT FIRE: only names them.</summary>
internal static class RecalculationApplyControlNameOnly
{
    internal static string Name() => nameof(RecalculationService.ApplyAsync) + nameof(RollbackService.RollbackAsync) + nameof(RollbackService.PreviewAsync);
}
