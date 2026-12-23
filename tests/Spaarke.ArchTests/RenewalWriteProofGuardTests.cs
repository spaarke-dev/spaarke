using System.Reflection;
using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405n (uac-r2 2026-12-22): a write of one renewal period needs a <c>RenewalWriteProof</c>, and only the renewal guard makes
/// one. IL scan of <c>Sprk.Bff.Api</c>:
/// <list type="number">
/// <item><c>RenewalWriteProof</c> is sealed, has one constructor, private, and no clone; its factory <c>Give</c> is called only by the guard's pass.</item>
/// <item>A proof is used (<c>SpendAsync</c>) only by the two writes that need one: the raise (<c>RaiseRenewalHandler.RaiseAsync</c>) and the executor's step
/// before a renewal Task's create (<c>PlanExecutor.BeforePeriodTaskAsync</c>), which is itself called only by <c>RunIntentAsync</c>, the one method of
/// the executor that creates an engine Event.</item>
/// <item>W3's write and W3's state read are pinned to the raise and to the guard's pass by <see cref="IpRenewalPeriodWriterCallerGuardTests"/>.</item>
/// </list>
/// The other half, that no renewal Task is created without a proof, is the executor's own (it faults) and is tested there
/// (<c>RenewalExecutorGuardTests</c>). Enforced by: this guard (Stop hook and CI), with must-fire controls (a second giver, a second user; as a call, a
/// lambda and a method group) and must-not-fire controls (the real assembly; a member that only holds a proof). Not covered: reflection,
/// <c>dynamic</c>. This is the guard's first form: task 405n's second part adds the recalculation's paths to it.
/// </summary>
public sealed class RenewalWriteProofGuardTests
{
    private const string CoreNs = "Sprk.Bff.Api.Services.Rules.Execution.Core";
    private const string Proof = CoreNs + ".RenewalWriteProof";
    private const string Executor = CoreNs + ".PlanExecutor";
    private const string Request = "Sprk.Bff.Api.Services.Rules.Evaluation.PlanExecutionRequest";
    private const string Creator = "Sprk.Bff.Api.Services.Rules.Execution.IEngineEventCreator";
    private const string Token = "System.Threading.CancellationToken";

    internal static readonly MemberSig Give = Sig(Proof, "Give", "System.Guid", "System.Guid", "System.String", "System.Int32",
        IpRenewalPeriodWriterCallerGuardTests.RowState, "System.Collections.Generic.IReadOnlyDictionary`2<System.Guid,System.String>",
        "System.Func`2<System.Threading.CancellationToken,System.Threading.Tasks.Task>",
        "System.Func`2<System.Threading.CancellationToken,System.Threading.Tasks.Task`1<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalPeriodRowState>>");

    internal static readonly MemberSig Spend = Sig(Proof, "SpendAsync", "System.Guid", "System.Guid", "System.String", "System.Int32", Token);

    /// <summary>The executor's step before a renewal Task's create.</summary>
    internal static readonly MemberSig BeforePeriodTask = Sig(Executor, "BeforePeriodTaskAsync",
        Request, "Spaarke.Rules.Plans.CreateTaskIntent", "System.Int32", Proof, Token);

    /// <summary>The methods that may use a proof.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedSpenders = new HashSet<MemberSig> { IpRenewalPeriodWriterCallerGuardTests.RaiseRenewalRaise, BeforePeriodTask };

    /// <summary>Every reference in <paramref name="references"/> that breaks one of the pins.</summary>
    internal static List<string> Problems(IReadOnlyList<Reference> references, ModuleDefinition? callers = null)
    {
        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, Give, new HashSet<MemberSig> { IpRenewalPeriodWriterCallerGuardTests.GuardPass }, callers);
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, Spend, AllowedSpenders, callers));
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, BeforePeriodTask,
            new HashSet<MemberSig> { RulesOutcomeHandlerCallerGuardTests.ExecutorRunIntent }, callers));
        problems.AddRange(references
            .Where(r => r.Outer == Executor && r.TargetType == Creator && r.TargetName == "CreateAsync" && r.Source != RulesOutcomeHandlerCallerGuardTests.ExecutorRunIntent.ToString())
            .Select(r => $"{r.Source} creates an engine Event; only {RulesOutcomeHandlerCallerGuardTests.ExecutorRunIntent} may, after the step before a renewal Task's create"));
        return problems;
    }

    [Fact(DisplayName = "405n proof (must not fire): only the guard's pass gives a proof; only the raise and the step before a renewal Task's create use one")]
    public void OnlyTheGuardGivesAProof_AndOnlyTheTwoWritesUseOne()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        var references = References(module);

        var problems = Problems(references, callers: module);
        problems.AddRange(DeclarationProblems(module, Give, "pinned target"));
        problems.AddRange(DeclarationProblems(module, Spend, "pinned target"));

        Assert.True(problems.Count == 0, "A renewal write is made only with the renewal guard's proof (task 405n):\n  " + string.Join("\n  ", problems));
        Assert.Contains(references, r => r.Outer == Executor && r.TargetType == Creator && r.TargetName == "CreateAsync"); // the scan sees the create
    }

    [Fact(DisplayName = "405n proof: sealed, one private constructor used only by its factory, no copy, and nothing of the row state is shown")]
    public void TheProofCannotBeMadeOrCopiedAnotherWay()
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var proof = typeof(RenewalWriteProof);

        Assert.True(proof.IsSealed);
        Assert.True(Assert.Single(proof.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)).IsPrivate);
        Assert.Null(proof.GetMethod("<Clone>$", All));
        Assert.Equal(["Give"], proof.GetMethods(All).Where(m => m.ReturnType == proof).Select(m => m.Name));
        Assert.All(proof.GetFields(All), f => Assert.True(f.IsPrivate, f.Name));
        Assert.Empty(proof.GetProperties(All));
        // The state leaves the proof only when it is used.
        Assert.DoesNotContain(proof.GetMethods(All), m => m.ReturnType == typeof(IpRenewalExpectedRow));

        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        Assert.Equal([Give.ToString()], References(module).Where(r => r.TargetType == Proof && r.TargetName == ".ctor").Select(r => r.Source).Distinct());
    }

    [Theory(DisplayName = "405n proof controls: a second giver or user fires, as a call, a lambda or a method group; a member that only holds a proof does not")]
    [InlineData(nameof(RenewalProofControls.GivesOne), "RenewalWriteProof::Give(")]
    [InlineData(nameof(RenewalProofControls.GivesOneInALambda), "RenewalWriteProof::Give(")]
    [InlineData(nameof(RenewalProofControls.UsesOneAsync), "RenewalWriteProof::SpendAsync(")]
    [InlineData(nameof(RenewalProofControls.KeepsItsUse), "RenewalWriteProof::SpendAsync(")]
    [InlineData(nameof(RenewalProofControls.HoldsOne), null)]
    public void Controls(string member, string? expected)
    {
        using var module = ModuleDefinition.ReadModule(typeof(RenewalProofControls).Assembly.Location);
        var source = $"Spaarke.ArchTests.RenewalProofControls::{member}(";
        var references = References(module).Where(r => r.Source.StartsWith(source, StringComparison.Ordinal)).ToList();

        var problems = Problems(references).Where(p => p.StartsWith(source, StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(references);
        if (expected is null)
            Assert.Empty(problems);
        else
            Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "405n proof control (must fire): another method of the executor that creates an engine Event")]
    public void AnotherCreateInTheExecutorFires()
    {
        var other = new Reference(Executor, $"{Executor}::OtherAsync({Token})", Creator, "CreateAsync", $"{Creator}::CreateAsync(x)", "Callvirt", null);

        Assert.Contains(Problems([other]), p => p.StartsWith($"{Executor}::OtherAsync(", StringComparison.Ordinal));
    }
}

/// <summary>CONTROLS (task 405n): ways to give or use a proof outside the pinned methods, and one that does neither. Never called.</summary>
internal static class RenewalProofControls
{
    internal static RenewalWriteProof GivesOne(IpRenewalExpectedRow state) =>
        RenewalWriteProof.Give(Guid.Empty, Guid.Empty, "R", 1, state, new Dictionary<Guid, string>(), _ => Task.CompletedTask, _ => Task.FromResult(IpRenewalPeriodRowState.NoRow));

    internal static Func<IpRenewalExpectedRow, RenewalWriteProof> GivesOneInALambda() =>
        state => RenewalWriteProof.Give(Guid.Empty, Guid.Empty, "R", 1, state, new Dictionary<Guid, string>(), _ => Task.CompletedTask, _ => Task.FromResult(IpRenewalPeriodRowState.NoRow));

    internal static async Task<bool> UsesOneAsync(RenewalWriteProof proof, CancellationToken ct) =>
        await proof.SpendAsync(Guid.Empty, Guid.Empty, "R", 1, ct).ConfigureAwait(false) is not null;

    internal static Func<Guid, Guid, string, int, CancellationToken, Task<IpRenewalExpectedRow?>> KeepsItsUse(RenewalWriteProof proof) => proof.SpendAsync;

    internal static string HoldsOne(RenewalWriteProof proof) => proof.ToString() ?? string.Empty;
}
