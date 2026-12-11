using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2a; uac-r2 2026-12-11, run token items 2 and 6). Two rules about how a family wizard run id binds.
/// <list type="number">
/// <item><b>Who asks the engine (IL scan of <c>Sprk.Bff.Api</c>, task 023's scan reused).</b> <c>IEngineRunConfirmation.VerifyAsync</c> is
/// referenced only by <c>IpWizardRunBinding.BindRunAsync</c>; <c>BindRunAsync</c> only by <c>IpWizardRunBinding.BindAsync</c>, which runs the
/// caller gate first; and <c>BindAsync</c> only by the methods in <see cref="AllowedBindCallers"/>: the IP family wizard's commit and
/// completion paths. That set is EMPTY in b2a (neither exists yet); b2b adds the commit, b2c the completion, each with uac-r2's sign-off and
/// the reason in a comment.</item>
/// <item><b>The run token's purpose is its own.</b> The literal <see cref="IpWizardRunTokenProtector.Purpose"/> appears in exactly one file under
/// <c>src/</c> (the protector), and no file under <c>src/</c> names <c>IpWizardRunTokenProtector.Purpose</c>, so no other protector can be
/// created under it (a shared purpose would let one token kind be replayed as another).</item>
/// </list>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI). Not covered: reflection and <c>dynamic</c> (code review).
/// </summary>
/// <remarks>
/// <para><b>Maintenance.</b> A new caller of <c>VerifyAsync</c> or <c>BindRunAsync</c> is not allowed: route it through
/// <c>IpWizardRunBinding.BindAsync</c>. A new caller of <c>BindAsync</c> (b2b's commit, b2c's completion) is added to
/// <see cref="AllowedBindCallers"/> by its full signature, with uac-r2's sign-off and the reason in a comment; the guard then also fails if
/// that caller stops referencing it (a rename). Renaming the binding methods: update the signatures below and keep the must-fire fixtures. A new
/// token kind gets its own purpose string; never reuse this one.</para>
/// </remarks>
public class IpWizardRunBindingGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    private const string Guid = "System.Guid";
    private const string Binding = "Sprk.Bff.Api.Services.Ip.IpWizardRunBinding";
    private const string BindRequest = "Sprk.Bff.Api.Services.Ip.IpWizardBindRequest";
    private const string Confirmation = "Sprk.Bff.Api.Services.Rules.Evaluation.IEngineRunConfirmation";

    internal static readonly MemberSig VerifyAsync = Sig(Confirmation, nameof(IEngineRunConfirmation.VerifyAsync), Guid, Guid, Guid, Ct);
    internal static readonly MemberSig BindRunAsync = Sig(Binding, "BindRunAsync", BindRequest, Ct);
    internal static readonly MemberSig BindAsync = Sig(Binding, "BindAsync", BindRequest, Ct);

    /// <summary>The engine question and the run lookup are asked only inside the binding, after its gate.</summary>
    internal static readonly IReadOnlyDictionary<MemberSig, MemberSig> PinnedChain = new Dictionary<MemberSig, MemberSig>
    {
        [VerifyAsync] = BindRunAsync,
        [BindRunAsync] = BindAsync,
    };

    /// <summary>The methods (full signature) allowed to reference <see cref="BindAsync"/>: the family wizard's commit and completion. Empty in b2a.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedBindCallers = new HashSet<MemberSig>();

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpWizardRunBindingGuardControlFixtures).Assembly.Location);

    private static List<string> ChainProblems(IReadOnlyList<Reference> references)
    {
        var problems = new List<string>();
        foreach (var (target, caller) in PinnedChain)
        {
            problems.AddRange(references
                .Where(r => r.Target == target.ToString() && r.Source != caller.ToString())
                .Select(r => $"{r.Source} references {r.Target} ({r.Opcode}); only {caller} may"));
        }

        return problems.Distinct(StringComparer.Ordinal).ToList();
    }

    // =====================================================================================
    // Rule 1, the real assembly (must not fire)
    // =====================================================================================

    [Fact(DisplayName = "IP wizard run binding: VerifyAsync is asked only by BindRunAsync, and BindRunAsync only by BindAsync")]
    public void TheEngineQuestionIsAskedOnlyInsideTheBinding()
    {
        using var module = Bff();
        var references = References(module);

        var problems = ChainProblems(references);
        foreach (var (target, caller) in PinnedChain)
        {
            if (!references.Any(r => r.Target == target.ToString() && r.Source == caller.ToString()))
                problems.Add($"{caller} never references {target} (renamed? update the pinned signatures)");
        }

        problems.AddRange(DeclarationProblems(module, BindRunAsync, "pinned caller"));
        problems.AddRange(DeclarationProblems(module, BindAsync, "pinned caller"));

        Assert.True(problems.Count == 0, "uac-r2 run token item 6: the engine run is verified only by the wizard's run binding, after its gate:\n  "
                                         + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP wizard run binding: only the family wizard's commit and completion reference BindAsync (none in b2a)")]
    public void OnlyTheCommitAndCompletionBind()
    {
        using var module = Bff();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), BindAsync, AllowedBindCallers, callers: module);

        Assert.True(problems.Count == 0, "uac-r2 run-binding: only the commit and completion bind a run:\n  " + string.Join("\n  ", problems));
    }

    // =====================================================================================
    // Rule 1, controls
    // =====================================================================================

    private const string Fixtures = "Spaarke.ArchTests.IpWizardRunBindingGuardControlFixtures";

    [Theory(DisplayName = "IP wizard run binding guard control (must fire): VerifyAsync asked directly, as a method group and in a lambda outside the binding")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.DirectVerify), "Callvirt")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.VerifyMethodGroup), "Ldvirtftn")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.VerifyInALambda), "Callvirt")]
    public void FiresOnAnEngineQuestionOutsideTheBinding(string fixture, string opcode)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        Assert.Contains(ChainProblems(references), p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal)
                                                         && p.Contains("::VerifyAsync(", StringComparison.Ordinal)
                                                         && p.Contains($"({opcode})", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP wizard run binding guard control (must fire): a caller of BindAsync that is not allowed")]
    public void FiresOnAnUnlistedBindCaller()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, BindAsync, AllowedBindCallers);

        Assert.Contains(problems, p => p.StartsWith($"{Fixtures}::{nameof(IpWizardRunBindingGuardControlFixtures.UnlistedBinder)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP wizard run binding guard control (must not fire): an allowed BindAsync caller passes; the scan sees the real chain")]
    public void AnAllowedBinderPasses_AndTheScanSeesTheRealChain()
    {
        using var controls = Controls();
        var references = References(controls).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpWizardRunBindingGuardControlFixtures.UnlistedBinder), Binding, BindRequest),
        };

        Assert.Empty(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, BindAsync, allowed, callers: controls));

        using var bff = Bff();
        var real = References(bff);
        Assert.Contains(real, r => r.Target == VerifyAsync.ToString() && r.Source == BindRunAsync.ToString());
    }

    // =====================================================================================
    // Rule 2: the purpose string is the run token's alone
    // =====================================================================================

    private static readonly string RepoRoot = FindRepoRoot();

    internal static List<string> PurposeProblems(IEnumerable<(string Path, string Text)> files, string purpose)
    {
        var holders = new List<string>();
        var problems = new List<string>();
        foreach (var (path, text) in files)
        {
            if (text.Contains("\"" + purpose + "\"", StringComparison.Ordinal))
                holders.Add(path);
            if (text.Contains("IpWizardRunTokenProtector.Purpose", StringComparison.Ordinal))
                problems.Add($"{path} names IpWizardRunTokenProtector.Purpose: give a new protector its own purpose");
        }

        if (holders.Count != 1)
            problems.Add($"the run token purpose appears in {holders.Count} files ({string.Join(", ", holders)}); exactly one (the protector) is allowed");
        return problems;
    }

    [Fact(DisplayName = "IP wizard run token: its Data Protection purpose appears once under src/ and is reused by nothing")]
    public void ThePurposeIsUnique()
    {
        var problems = PurposeProblems(SourceFiles(), IpWizardRunTokenProtector.Purpose);

        Assert.True(problems.Count == 0, "uac-r2 run token item 2 (own purpose string):\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP wizard run token guard controls: a second file with the purpose and a reuse of the constant fire; one holder passes")]
    public void PurposeControls()
    {
        const string purpose = "Some.Purpose.v1";
        var holder = ("src/a/Protector.cs", $"const string Purpose = \"{purpose}\";");

        Assert.Empty(PurposeProblems([holder, ("src/b/Other.cs", "CreateProtector(\"Other.Purpose\")")], purpose));
        Assert.Contains(PurposeProblems([holder, ("src/b/Copy.cs", $"CreateProtector(\"{purpose}\")")], purpose),
            p => p.Contains("appears in 2 files", StringComparison.Ordinal));
        Assert.Contains(PurposeProblems([holder, ("src/b/Reuse.cs", "CreateProtector(IpWizardRunTokenProtector.Purpose)")], purpose),
            p => p.StartsWith("src/b/Reuse.cs names", StringComparison.Ordinal));
        Assert.Contains(PurposeProblems([("src/b/Other.cs", "x")], purpose), p => p.Contains("appears in 0 files", StringComparison.Ordinal));
    }

    private static IEnumerable<(string Path, string Text)> SourceFiles()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var path = Path.GetRelativePath(RepoRoot, file).Replace('\\', '/');
            if (path.Contains("/obj/", StringComparison.Ordinal) || path.Contains("/bin/", StringComparison.Ordinal)
                || path.Contains("/node_modules/", StringComparison.Ordinal))
            {
                continue;
            }

            yield return (path, File.ReadAllText(file));
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate the repository root from the test output directory.");
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpWizardRunBindingGuardTests"/>: never called. They live in the test assembly, so they are not
/// violations (the rule scans <c>Sprk.Bff.Api</c>).</summary>
internal static class IpWizardRunBindingGuardControlFixtures
{
    internal static Task<EngineRunConfirmationResult> DirectVerify(IEngineRunConfirmation engine) =>
        engine.VerifyAsync(System.Guid.Empty, System.Guid.Empty, System.Guid.Empty, CancellationToken.None);

    internal static Func<System.Guid, System.Guid, System.Guid, CancellationToken, Task<EngineRunConfirmationResult>> VerifyMethodGroup(IEngineRunConfirmation engine) =>
        engine.VerifyAsync;

    internal static Func<Task<EngineRunConfirmationResult>> VerifyInALambda(IEngineRunConfirmation engine) =>
        () => engine.VerifyAsync(System.Guid.Empty, System.Guid.Empty, System.Guid.Empty, CancellationToken.None);

    internal static Task<IpWizardBindResult> UnlistedBinder(IpWizardRunBinding binding, IpWizardBindRequest request) =>
        binding.BindAsync(request, CancellationToken.None);
}
