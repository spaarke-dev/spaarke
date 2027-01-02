using Mono.Cecil;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405ah: who may ask the engine for the last day a renewal period could be paid (<c>EngineLapseDate.LastPayableDateAsync</c>), and who may
/// have a period planned again from its own row (<c>RenewalInputsReader.PlanOwnPeriodAsync</c>). Both read the facts of a right as the application, so each has a closed list of
/// callers, by full signature.
/// </summary>
/// <remarks>
/// <para><b>The lists.</b> The planning has one caller, the answer. The answer has one: IP's gateway (<c>RulesEngineIpGateway.LastPayableDateAsync</c>), under uac-r2's review; who may
/// call the gateway's method is pinned by <c>IpLapseGuardTests</c>. Every reference counts: a call, a call in a lambda and a method group.</para>
/// <para><b>Enforced by this test</b> (compiled IL of <c>Sprk.Bff.Api</c>), with must-fire controls (a call, a lambda, a method group) and a must-not-fire control (the name alone).</para>
/// <para><b>Not covered:</b> reflection.</para>
/// </remarks>
public sealed class IpLapseDateGuardTests
{
    private const string Caller = "Sprk.Bff.Api.Services.Rules.Facts.FactCaller";
    private const string Ct = "System.Threading.CancellationToken";

    internal static readonly MemberSig Answer = Sig("Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.EngineLapseDate", "LastPayableDateAsync",
        "System.Guid", "System.Guid", "System.Int32", Caller, Ct);

    internal static readonly MemberSig Planning = Sig("Sprk.Bff.Api.Services.Rules.Evaluation.RenewalInputsReader", "PlanOwnPeriodAsync",
        "System.Guid", "System.Guid", "System.Int32", Caller, Ct);

    /// <summary>The methods that may call <see cref="Answer"/>.</summary>
    internal static readonly IReadOnlySet<MemberSig> AnswerCallers = new HashSet<MemberSig>
    {
        Sig("Sprk.Bff.Api.Services.Ip.Engine.RulesEngineIpGateway", "LastPayableDateAsync", "System.Guid", "System.Guid", "System.Int32", Ct),
    };

    /// <summary>The methods that may call <see cref="Planning"/>.</summary>
    internal static readonly IReadOnlySet<MemberSig> PlanningCallers = new HashSet<MemberSig> { Answer };

    [Fact(DisplayName = "405ah: the last payable day of a period is asked only by the callers listed here, and only the answer has a period planned from its own row")]
    public void OnlyTheListedCallers()
    {
        using var module = ModuleDefinition.ReadModule(typeof(EngineLapseDate).Assembly.Location);
        var references = References(module);

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, Answer, AnswerCallers, module);
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, Planning, PlanningCallers, module));
        problems.AddRange(DeclarationProblems(module, Answer, "pinned target"));
        problems.AddRange(DeclarationProblems(module, Planning, "pinned target"));

        Assert.True(problems.Count == 0, "The last payable day of a renewal period has a closed list of callers:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "405ah: a caller that is not listed fires, as a call, in a lambda and as a method group; the name alone does not (controls)")]
    public void AnotherCaller_Fires()
    {
        using var module = ModuleDefinition.ReadModule(typeof(LapseDateControl).Assembly.Location);
        var references = References(module).Where(r => r.Outer == typeof(LapseDateControl).FullName).ToList();

        var problems = string.Join("\n", IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, Answer, AnswerCallers)
            .Concat(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, Planning, PlanningCallers)));

        Assert.Contains(nameof(LapseDateControl.Call), problems);
        Assert.Contains(nameof(LapseDateControl.InALambda), problems);
        Assert.Contains(nameof(LapseDateControl.AsAMethodGroup), problems);
        Assert.Contains(nameof(LapseDateControl.Plans), problems);
        Assert.DoesNotContain(nameof(LapseDateControl.NameOnly), problems);
    }
}

/// <summary>Asks for the last payable day from outside the listed callers: every method but <see cref="NameOnly"/> must be flagged. Never run.</summary>
internal static class LapseDateControl
{
    internal static Task<EngineLapseDateAnswer> Call(EngineLapseDate date, FactCaller caller) => date.LastPayableDateAsync(Guid.Empty, Guid.Empty, 1, caller, CancellationToken.None);

    internal static Func<Task<EngineLapseDateAnswer>> InALambda(EngineLapseDate date, FactCaller caller) =>
        () => date.LastPayableDateAsync(Guid.Empty, Guid.Empty, 1, caller, CancellationToken.None);

    internal static Func<Guid, Guid, int, FactCaller, CancellationToken, Task<EngineLapseDateAnswer>> AsAMethodGroup(EngineLapseDate date) => date.LastPayableDateAsync;

    internal static Task<RenewalPeriodPlan> Plans(RenewalInputsReader reader, FactCaller caller) =>
        reader.PlanOwnPeriodAsync(Guid.Empty, Guid.Empty, 1, caller, CancellationToken.None);

    internal static string NameOnly() => nameof(EngineLapseDate.LastPayableDateAsync) + nameof(RenewalInputsReader.PlanOwnPeriodAsync);
}
