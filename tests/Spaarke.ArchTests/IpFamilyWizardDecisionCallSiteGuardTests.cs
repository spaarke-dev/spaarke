using System.Reflection;
using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Signals;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 037a (owner 2026-12-11, decision 1; uac-r2 reviews 037a before 037b): the family wizard's Decision Record entry,
/// <c>DecisionRecordWriter.WriteIpFamilyWizardDecisionAsync</c>, writes a record under a family with the person it is handed as decider and
/// requester, so WHO may call it is pinned. An IL scan of <c>Sprk.Bff.Api</c> (task 023's <see cref="IpCloseWriterCallSiteGuardTests"/> scan,
/// reused, not copied) pins:
/// <list type="number">
/// <item><b>One declaration.</b> The entry is declared exactly once across <c>DecisionRecordWriter</c> and its nested types, with its full
/// signature (an overload or a same-named nested method is a second entry point and fails).</item>
/// <item><b>Its callers.</b> Every reference to it (a call, a method group <c>ldftn</c>, an expression tree <c>ldtoken</c>, a lambda attributed to
/// the method it was written in) comes from a method in <see cref="AllowedCallers"/>, by full signature. The set was empty in 037a; task 037b
/// slice b3b added one method with uac-r2's sign-off (037a-accepted condition 2): first the run-completion job's
/// <c>IpWizardRunCompletionJobHandler.RecordDecisionAsync</c>, then (uac-r2 b3b pass-1 pre-review ruling 2, 2026-12-15) the shared recorder
/// <c>IpWizardDecisionRecorder.RecordAsync</c> that both the job and the commit's Failed record go through.</item>
/// <item><b>The recorder's callers.</b> <c>IpWizardDecisionRecorder.RecordAsync</c> is declared once and referenced by exactly the two methods in
/// <see cref="AllowedRecorderCallers"/> (ruling 2): the job's <c>RecordDecisionAsync</c> and the commit's <c>RecordFailedAsync</c>. A third caller
/// fails (must-fire control <see cref="IpFamilyWizardGuardControlFixtures.ThirdRecorderCaller"/>).</item>
/// <item><b>Not public.</b> The entry stays <c>internal</c>, so no other assembly reaches it (reflection).</item>
/// </list>
/// The one <c>CreateRequest</c> rule (in <c>CommitIpCloseAsync</c> only) is <see cref="IpCloseWriterCallSiteGuardTests"/>'s and still holds: this
/// entry creates through the writer's shared create. Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI). Must-fire controls:
/// <see cref="IpFamilyWizardGuardControlFixtures"/>, <see cref="IpFamilyWizardGuardOverloadFixture"/>. Not covered: reflection and
/// <c>dynamic</c> (code review).
/// </summary>
public class IpFamilyWizardDecisionCallSiteGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    private const string WizardRequest = "Sprk.Bff.Api.Services.Signals.IpFamilyWizardDecisionRecordRequest";
    private const string EntryName = "WriteIpFamilyWizardDecisionAsync";

    /// <summary>The pinned entry, by full signature.</summary>
    internal static readonly MemberSig WizardEntry = Sig(RecordsWriter, EntryName, WizardRequest, Ct);

    private const string Row = "Sprk.Bff.Api.Services.Ip.IpWizardRunRow";

    /// <summary>The shared recorder: the writer's one caller, building the record from a run row only (b3b).</summary>
    internal static readonly MemberSig Recorder = Sig(
        "Sprk.Bff.Api.Services.Ip.IpWizardDecisionRecorder", "RecordAsync", "System.Guid", Row, RecordsWriter,
        "Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer", "Microsoft.Extensions.Logging.ILogger", Ct);

    /// <summary>The run-completion job's one method that writes the run's Decision Record (Completed, and the job's Failed).</summary>
    internal static readonly MemberSig JobRecordDecision = Sig(
        "Sprk.Bff.Api.Services.Ip.IpWizardRunCompletionJobHandler", "RecordDecisionAsync", "System.Guid", Row, Ct);

    /// <summary>The commit's one method that writes the Decision Record of a run it wrote Failed (a member create faulted). uac-r2 b3b pass 1
    /// (F2): it takes no token (the record is written under <c>CancellationToken.None</c>, after Failed is committed); the same caller.</summary>
    internal static readonly MemberSig CommitRecordFailed = Sig("Sprk.Bff.Api.Services.Ip.IpFamilyWizardService", "RecordFailedAsync", "System.Guid", Row);

    /// <summary>The methods (full signature) allowed to reference <see cref="WizardEntry"/>.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedCallers = new HashSet<MemberSig>
    {
        // Task 037b b3b, uac-r2 sign-off (037a-accepted condition 2), moved into the shared recorder by uac-r2 b3b pass-1 pre-review ruling 2,
        // 2026-12-15: the one caller. It is handed only a server-recorded run row read as the application (its run key and inputs hash checked),
        // Completed or Failed, takes the row's requester as the decider and a Completed row's completer only; every value comes from the row.
        Recorder,
    };

    /// <summary>The methods (full signature) allowed to reference <see cref="Recorder"/>: exactly two.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedRecorderCallers = new HashSet<MemberSig>
    {
        // uac-r2 b3b pass-1 pre-review ruling 2, 2026-12-15: the job (re-reads the row from the run key its message carries) and the commit's
        // Failed record (the row the run writer read as the application, with the Failed progress it then wrote). A third caller needs uac-r2.
        JobRecordDecision,
        CommitRecordFailed,
    };

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpFamilyWizardGuardControlFixtures).Assembly.Location);

    /// <summary>Every reference to <paramref name="target"/> from a source not in <paramref name="allowed"/>, and, when <paramref name="callers"/>
    /// is given, each allowed caller that is not declared exactly once or never references the target.</summary>
    internal static List<string> CallerProblems(
        IReadOnlyList<Reference> references, MemberSig target, IReadOnlySet<MemberSig> allowed, ModuleDefinition? callers = null)
    {
        var allowedText = allowed.Select(a => a.ToString()).ToHashSet(StringComparer.Ordinal);
        var problems = references
            .Where(r => r.Target == target.ToString() && !allowedText.Contains(r.Source))
            .Select(r => $"{r.Source} references {r.Target} ({r.Opcode}); allowed: "
                         + (allowed.Count == 0 ? "none (a new caller needs uac-r2's sign-off)" : string.Join(", ", allowedText)))
            .ToList();

        if (callers is not null)
        {
            foreach (var caller in allowed)
            {
                problems.AddRange(DeclarationProblems(callers, caller, "allowed caller"));
                if (!references.Any(r => r.Target == target.ToString() && r.Source == caller.ToString()))
                    problems.Add($"{target}: its allowed caller {caller} never references it (renamed? update AllowedCallers)");
            }
        }

        return problems.Distinct(StringComparer.Ordinal).ToList();
    }

    // =====================================================================================
    // The real assembly (must not fire)
    // =====================================================================================

    [Fact(DisplayName = "IP family wizard: the Decision Record entry is declared once, with its pinned signature")]
    public void TheEntryIsDeclaredOnce()
    {
        using var module = Bff();

        var problems = DeclarationProblems(module, WizardEntry, "pinned target");

        Assert.True(problems.Count == 0, "The family wizard's Decision Record entry must stay ONE method (task 037a):\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP family wizard: only an allowed caller references the Decision Record entry (the shared recorder, b3b)")]
    public void OnlyAnAllowedCallerReferencesTheEntry()
    {
        using var module = Bff();

        var problems = CallerProblems(References(module), WizardEntry, AllowedCallers, callers: module);

        Assert.True(problems.Count == 0,
            "The family wizard's Decision Record entry names the person it is handed as decider and requester, so its callers are pinned "
            + "(task 037a; uac-r2 reviews a new caller):\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP family wizard: the shared recorder is declared once and referenced by exactly its two callers (the job and the commit's Failed record)")]
    public void OnlyTheTwoAllowedCallersReferenceTheRecorder()
    {
        using var module = Bff();

        var problems = DeclarationProblems(module, Recorder, "pinned target")
            .Concat(CallerProblems(References(module), Recorder, AllowedRecorderCallers, callers: module)).ToList();

        Assert.True(AllowedRecorderCallers.Count == 2, "uac-r2 b3b pass-1 pre-review ruling 2: exactly two callers of the recorder");
        Assert.True(problems.Count == 0,
            "The wizard's Decision Record recorder is called by the run-completion job and the commit's Failed record only "
            + "(uac-r2 b3b pass-1 pre-review ruling 2, 2026-12-15):\n  " + string.Join("\n  ", problems));
    }

    /// <summary>Review finding 8: the entry's own building blocks (its validation, which makes the plan, and its review shape) are referenced only
    /// by the entry, so a second writer method under another name cannot assemble a wizard record from them without failing here.</summary>
    internal static readonly IReadOnlyDictionary<MemberSig, MemberSig> EntryParts = new Dictionary<MemberSig, MemberSig>
    {
        [Sig(RecordsWriter, "ValidateIpFamilyWizard", WizardRequest)] = WizardEntry,
        [Sig(RecordsWriter, "IpFamilyWizardReview", WizardRequest, $"{RecordsWriter}/Plan", "System.Guid", "Sprk.Bff.Api.Services.Signals.DecisionRecordCore")] = WizardEntry,
    };

    [Fact(DisplayName = "IP family wizard: the entry's validation and review shape are declared once and referenced only by the entry")]
    public void TheEntrysPartsAreUsedOnlyByTheEntry()
    {
        using var module = Bff();

        var problems = PinProblems(References(module), EntryParts, targets: module, callers: module);

        Assert.True(problems.Count == 0, "The family wizard record is assembled only by its entry (task 037a):\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP family wizard: the Decision Record entry is not public")]
    public void TheEntryIsNotPublic()
    {
        var entry = typeof(DecisionRecordWriter).GetMethod(EntryName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        Assert.NotNull(entry);
        Assert.True(entry!.IsAssembly, $"{EntryName} must stay internal (task 037a): no other assembly may call it.");
    }

    // =====================================================================================
    // Must-fire and must-not-fire controls (fixtures in this test assembly)
    // =====================================================================================

    private const string Fixtures = "Spaarke.ArchTests.IpFamilyWizardGuardControlFixtures";
    private const string OverloadFixture = "Spaarke.ArchTests.IpFamilyWizardGuardOverloadFixture";

    [Theory(DisplayName = "IP family wizard guard control (must fire): a direct call, a method group, a lambda and an expression tree each reference the entry from a method that is not allowed")]
    [InlineData(nameof(IpFamilyWizardGuardControlFixtures.DirectCaller), "Callvirt")]
    [InlineData(nameof(IpFamilyWizardGuardControlFixtures.MethodGroup), "Ldftn")]
    [InlineData(nameof(IpFamilyWizardGuardControlFixtures.InALambda), "Callvirt")]
    [InlineData(nameof(IpFamilyWizardGuardControlFixtures.ExpressionTree), "Ldtoken")]
    public void FiresOnEachForbiddenShape(string fixture, string opcode)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        var problems = CallerProblems(references, WizardEntry, AllowedCallers);

        Assert.Contains(problems, p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal)
                                       && p.Contains($"::{EntryName}(", StringComparison.Ordinal) && p.Contains($"({opcode})", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP family wizard guard control (must fire): a second caller beside the shared recorder fails the real pin")]
    public void ASecondCallerBesideTheRecorder_FailsTheRealPin()
    {
        using var bff = Bff();
        using var controls = Controls();
        var references = References(bff).Concat(References(controls).Where(r => r.Outer == Fixtures)).ToList();

        var problems = CallerProblems(references, WizardEntry, AllowedCallers, callers: bff);

        Assert.Contains(problems, p => p.StartsWith($"{Fixtures}::{nameof(IpFamilyWizardGuardControlFixtures.DirectCaller)}(", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.StartsWith(Recorder.ToString(), StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("never references it", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP family wizard guard control (must fire): a third caller of the shared recorder fails the real two-caller pin")]
    public void AThirdRecorderCaller_FailsTheRealPin()
    {
        using var bff = Bff();
        using var controls = Controls();
        var references = References(bff).Concat(References(controls).Where(r => r.Outer == Fixtures)).ToList();

        var problems = CallerProblems(references, Recorder, AllowedRecorderCallers, callers: bff);

        Assert.Contains(problems, p => p.StartsWith($"{Fixtures}::{nameof(IpFamilyWizardGuardControlFixtures.ThirdRecorderCaller)}(", StringComparison.Ordinal)
                                       && p.Contains("::RecordAsync(", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.StartsWith(JobRecordDecision.ToString(), StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.StartsWith(CommitRecordFailed.ToString(), StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("never references it", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP family wizard guard control (must not fire): a reference from an allowed caller passes; the others still fire")]
    public void AnAllowedCallerPasses_AndOnlyIt()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpFamilyWizardGuardControlFixtures.DirectCaller), RecordsWriter, WizardRequest),
        };

        var problems = CallerProblems(references, WizardEntry, allowed, callers: module);

        // Each problem starts with the referencing method (the allowed list is quoted after it).
        Assert.DoesNotContain(problems, p => p.StartsWith($"{Fixtures}::{nameof(IpFamilyWizardGuardControlFixtures.DirectCaller)}(", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("never references it", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith($"{Fixtures}::{nameof(IpFamilyWizardGuardControlFixtures.MethodGroup)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP family wizard guard control (must fire): an allowed caller that never references the entry, and an overload of the entry")]
    public void FiresOnAMissingCallerAndOnAnOverload()
    {
        using var module = Controls();
        var allowed = new HashSet<MemberSig> { Sig(Fixtures, nameof(IpFamilyWizardGuardControlFixtures.Unrelated)) };

        Assert.Contains(CallerProblems([], WizardEntry, allowed, callers: module), p => p.Contains("never references it", StringComparison.Ordinal));
        Assert.Contains(DeclarationProblems(module, Sig(OverloadFixture, EntryName, WizardRequest, Ct), "pinned target"),
            p => p.Contains("is declared 2 times across", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP family wizard guard control: the real entry is found by the scan (the scan reads the right assembly and signature)")]
    public void TheScanSeesTheRealEntry()
    {
        using var module = Bff();

        Assert.Contains(module.GetType(RecordsWriter).Methods, m => SigOf(m) == WizardEntry);
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpFamilyWizardDecisionCallSiteGuardTests"/>: never called. Each references the family wizard's
/// Decision Record entry in one shape the guard must catch; they live in the test assembly, so they are not violations (the rule scans
/// <c>Sprk.Bff.Api</c>).</summary>
internal static class IpFamilyWizardGuardControlFixtures
{
    internal static Task<DecisionRecordWriteResult> DirectCaller(DecisionRecordWriter records, IpFamilyWizardDecisionRecordRequest request) =>
        records.WriteIpFamilyWizardDecisionAsync(request, CancellationToken.None);

    internal static Func<IpFamilyWizardDecisionRecordRequest, CancellationToken, Task<DecisionRecordWriteResult>> MethodGroup(DecisionRecordWriter records) =>
        records.WriteIpFamilyWizardDecisionAsync;

    internal static Func<Task<DecisionRecordWriteResult>> InALambda(DecisionRecordWriter records, IpFamilyWizardDecisionRecordRequest request) =>
        () => records.WriteIpFamilyWizardDecisionAsync(request, CancellationToken.None);

    internal static System.Linq.Expressions.Expression<Func<DecisionRecordWriter, Task<DecisionRecordWriteResult>>> ExpressionTree(
        IpFamilyWizardDecisionRecordRequest request) =>
        records => records.WriteIpFamilyWizardDecisionAsync(request, CancellationToken.None);

    /// <summary>A third caller of the shared recorder (uac-r2 b3b pass-1 pre-review ruling 2 allows two).</summary>
    internal static Task<string?> ThirdRecorderCaller(
        IpWizardRunRow run, DecisionRecordWriter records, Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer shares) =>
        IpWizardDecisionRecorder.RecordAsync(run.RunId, run, records, shares, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None);

    internal static void Unrelated()
    {
    }
}

/// <summary>Must-fire control for the declaration count: two <c>WriteIpFamilyWizardDecisionAsync</c> declarations (an overload).</summary>
internal sealed class IpFamilyWizardGuardOverloadFixture
{
    internal Task WriteIpFamilyWizardDecisionAsync(IpFamilyWizardDecisionRecordRequest request, CancellationToken ct) => Task.CompletedTask;

    internal Task WriteIpFamilyWizardDecisionAsync(IpFamilyWizardDecisionRecordRequest request) => Task.CompletedTask;
}
