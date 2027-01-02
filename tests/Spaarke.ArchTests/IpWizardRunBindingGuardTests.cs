using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2a; uac-r2 2026-12-11, run token items 2 and 6). Two rules about how a family wizard run id binds.
/// <list type="number">
/// <item><b>Who touches a run handle (IL scan of <c>Sprk.Bff.Api</c>, task 023's scan reused; <see cref="Pins"/>).</b>
/// <c>IEngineRunConfirmation.VerifyAsync</c>, and <c>VerifyAsync</c> of every type that implements it (uac-r2 b2a review K1), are referenced
/// only by <c>IpWizardRunBinding.BindRunAsync</c>; <c>BindRunAsync</c> only by <c>IpWizardRunBinding.BindAsync</c>, which runs the caller gate
/// first; the run token is read (<c>IpWizardRunTokenProtector.TryRead</c>) only by the preview and <c>BindRunAsync</c>, and issued
/// (<c>Issue</c>) only by the preview; the run table is looked up or started (<c>IpWizardRunWriter.FindAsync</c>, <c>StartAsync</c>) only by
/// <c>BindRunAsync</c> and the writer itself. <c>BindAsync</c> is referenced only by the methods in <see cref="AllowedBindCallers"/>: the IP
/// family wizard's commit and completion paths. That set is EMPTY in b2a (neither exists yet); b2b adds the commit, b2c the completion, each
/// with uac-r2's sign-off and the reason in a comment.</item>
/// <item><b>The run token's purpose is its own.</b> The literal <see cref="IpWizardRunTokenProtector.Purpose"/> appears in exactly one file under
/// <c>src/</c> (the protector), and no file under <c>src/</c> names <c>IpWizardRunTokenProtector.Purpose</c>, so no other protector can be
/// created under it (a shared purpose would let one token kind be replayed as another).</item>
/// </list>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI). Not covered: reflection and <c>dynamic</c> (code review).
/// </summary>
/// <remarks>
/// <para><b>Maintenance.</b> A new caller of <c>VerifyAsync</c>, <c>BindRunAsync</c>, <c>TryRead</c>, <c>Issue</c>, <c>FindAsync</c> or
/// <c>StartAsync</c> (or <c>IpWizardMemberWriter.CreateAsync</c>) is not allowed without uac-r2's sign-off: route it through <c>IpWizardRunBinding.BindAsync</c>, or add it to its
/// <see cref="Pins"/> entry with the reason in a comment. A new implementer of <c>IEngineRunConfirmation</c> is pinned automatically. A new caller of <c>BindAsync</c> (b2b's commit, b2c's completion) is added to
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
    private const string Protector = "Sprk.Bff.Api.Services.Ip.IpWizardRunTokenProtector";
    private const string Writer = "Sprk.Bff.Api.Services.Ip.IpWizardRunWriter";
    private const string Preview = "Sprk.Bff.Api.Services.Ip.IpFamilyWizardService";
    private const string MemberWriter = "Sprk.Bff.Api.Services.Ip.IpWizardMemberWriter";
    private const string FactSource = "Sprk.Bff.Api.Services.Ip.IpFactSource";
    private const string Row = "Sprk.Bff.Api.Services.Ip.IpWizardRunRow";

    internal static readonly MemberSig VerifyAsync = Sig(Confirmation, nameof(IEngineRunConfirmation.VerifyAsync), Guid, Guid, Guid, Guid, Ct);
    internal static readonly MemberSig BindRunAsync = Sig(Binding, "BindRunAsync", BindRequest, Guid, Ct);
    internal static readonly MemberSig BindAsync = Sig(Binding, "BindAsync", BindRequest, Ct);
    internal static readonly MemberSig PreviewAsync = Sig(Preview, "PreviewAsync", "Sprk.Bff.Api.Services.Ip.IpFamilyWizardRequest", "System.String", Ct);
    internal static readonly MemberSig TryRead = Sig(Protector, "TryRead", "System.String");
    internal static readonly MemberSig Issue = Sig(Protector, "Issue", "Sprk.Bff.Api.Services.Ip.IpWizardRunTokenPayload");
    internal static readonly MemberSig FindAsync = Sig(Writer, "FindAsync", Guid, Ct);
    internal static readonly MemberSig StartAsync = Sig(Writer, "StartAsync", "Sprk.Bff.Api.Services.Ip.IpWizardBoundRun", "Sprk.Bff.Api.Services.Ip.IpWizardRunInputs/InputsHash/Canonical", "System.Int32", Ct);
    internal static readonly MemberSig StartRowAsync = Sig(Writer, "StartRowAsync", "Sprk.Bff.Api.Services.Ip.IpWizardRunStart", Ct);
    internal static readonly MemberSig BoundRunCtor = Sig("Sprk.Bff.Api.Services.Ip.IpWizardBoundRun", ".ctor", Guid, Guid, Guid, "System.String", "Sprk.Bff.Api.Services.Ip.IpWizardRunInputs/InputsHash", Guid, "System.Boolean");
    internal static readonly MemberSig CommitAsync = Sig(Preview, "CommitAsync", "Sprk.Bff.Api.Services.Ip.IpFamilyWizardRequest", "Sprk.Bff.Api.Services.Ip.IpWizardCommitCaller", "System.String", Ct);
    internal static readonly MemberSig SettleAfterConflictAsync = Sig(Writer, "SettleAfterConflictAsync", Guid, "Sprk.Bff.Api.Services.Ip.IpWizardRunProgress", Ct);
    internal static readonly MemberSig UpdateProgressAsync = Sig(Writer, "UpdateProgressAsync", "Sprk.Bff.Api.Services.Ip.IpWizardRunRow", "Sprk.Bff.Api.Services.Ip.IpWizardRunProgress", Ct);
    internal static readonly MemberSig MemberCreateAsync = Sig(MemberWriter, "CreateAsync", "Sprk.Bff.Api.Services.Ip.IpWizardBoundRun", "Sprk.Bff.Api.Services.Ip.IpWizardMemberSpec", "Sprk.Bff.Api.Services.Ip.IpWizardCommitCaller", "System.String", Ct);

    /// <summary>Task 061: the fact read's links-pending signal (the right's filing batch id, then the run row's status). See the pin below.</summary>
    internal static readonly MemberSig StoredCompleterGetter = Sig(Row, "get_StoredCompleter");
    internal static readonly MemberSig CompletedByGetter = Sig(Row, "get_CompletedBy");
    internal static readonly MemberSig RowPrintMembers = Sig(Row, "PrintMembers", "System.Text.StringBuilder");
    internal static readonly MemberSig LinksPendingAsync = Sig(FactSource, "LinksPendingAsync", "Spaarke.Rules.Data.IpFactRight", Ct);

    /// <summary>One pinned member: the methods allowed to reference it, whether each of them must (a rename check), and a type whose own
    /// methods may also reference it (the writer's internal use of its own lookup).</summary>
    internal sealed record Pin(MemberSig Target, IReadOnlySet<MemberSig> Callers, bool CallersMustReference, string? OwnType = null);

    /// <summary>The run handles and the run table are touched only inside the binding (after its gate) and, for the token, the preview.</summary>
    internal static readonly IReadOnlyList<Pin> Pins =
    [
        new(VerifyAsync, new HashSet<MemberSig> { BindRunAsync }, CallersMustReference: true),
        new(BindRunAsync, new HashSet<MemberSig> { BindAsync }, CallersMustReference: true),
        new(TryRead, new HashSet<MemberSig> { PreviewAsync, BindRunAsync }, CallersMustReference: true),
        new(Issue, new HashSet<MemberSig> { PreviewAsync }, CallersMustReference: true),
        // Task 061 (the IP fact read, rules engine linksPending): the fact source looks the run row up by the id on the right's own filing
        // batch column, read-only and for its status alone (Completed or not), to say a right's links are not all written yet. It hands the row
        // to nobody, mints no run handle and takes no token. Accepted by uac-r2 2026-12-13 (ruling 3 on task 061): status and family only,
        // after the access checks.
        // Task 037b b3a (uac-r2 b3a ruling 1b): the run-completion job re-reads the row through the writer, as the application, from the run
        // key its message carries (nothing else), and refuses a row whose status, run key or inputs hash is not the one it needs; its
        // final-delivery path re-reads it to write Failed. It returns no row content to anyone.
        new(FindAsync, new HashSet<MemberSig> { BindRunAsync, LinksPendingAsync, IpWizardRunJobWriterGuardTests.JobComplete, IpWizardRunJobWriterGuardTests.JobFail },
            CallersMustReference: true, OwnType: Writer),
        // Task 037b b2b (uac-r2 b1+b2a pass 2, K4): a run is started only by the family wizard's commit, with a bound run and the one
        // factory's canonical inputs; the raw start (id, action, JSON) is the writer's own (no BFF caller), and a bound run is minted only by
        // the binding after its gate.
        new(StartAsync, new HashSet<MemberSig> { CommitAsync }, CallersMustReference: true, OwnType: Writer),
        new(StartRowAsync, new HashSet<MemberSig>(), CallersMustReference: false, OwnType: Writer),
        new(BoundRunCtor, new HashSet<MemberSig> { BindRunAsync }, CallersMustReference: true),
        // uac-r2 pass 2 (K1): the run row's progress is written only by the writer itself and the commit path (b2b, uac-r2 b1+b2a pass 2); b2c
        // and the run job are added with uac-r2's sign-off. The writer decides from its own read of the row, never from the row it is handed.
        // Task 037b b3a (uac-r2 b3a scope): the run job moves a Completing run to Completed (its links written, its members' links complete)
        // or, after its final delivery, to Failed with a reason code, through the same writer (row-version conditional, deciding from its own
        // re-read, stamping the pending completer at Completed).
        new(UpdateProgressAsync, new HashSet<MemberSig> { CommitAsync, IpWizardRunJobWriterGuardTests.JobComplete, IpWizardRunJobWriterGuardTests.JobFail },
            CallersMustReference: true, OwnType: Writer),
        // Task 037b K-b2b-1: the commit that lost the progress race re-reads the run through the writer (status only, no row content, K2) and settles it (K2 of b2b pass 1).
        new(SettleAfterConflictAsync, new HashSet<MemberSig> { CommitAsync }, CallersMustReference: true, OwnType: Writer),
        // uac-r2 b2b pass 2 (F4): a member right is created only by the commit, under a bound run (the writer takes its run id from nothing
        // else), so no other path can write a run key with a raw run id.
        new(MemberCreateAsync, new HashSet<MemberSig> { CommitAsync }, CallersMustReference: true),
    ];

    /// <summary><see cref="Pins"/> plus <c>VerifyAsync</c> of every type of <paramref name="module"/> that implements the engine question
    /// (K1: a call on the concrete type is the same question).</summary>
    internal static IReadOnlyList<Pin> PinsOf(ModuleDefinition module) =>
    [
        .. Pins,
        .. module.GetTypes()
            .Where(t => t.Interfaces.Any(i => i.InterfaceType.FullName == Confirmation))
            .SelectMany(t => t.Methods.Where(m => m.Name == nameof(IEngineRunConfirmation.VerifyAsync) || m.Name == Confirmation + "." + nameof(IEngineRunConfirmation.VerifyAsync)))
            .Select(m => new Pin(SigOf(m), new HashSet<MemberSig> { BindRunAsync }, CallersMustReference: false)),
        StoredCompleterPin(module),
    ];

    /// <summary>uac-r2 b2c pass 2 (F4-1): the run row's raw completer column holds the PENDING completer while a run is Completing, so it is
    /// read only by the writer itself and by the row's own members (<c>CompletedBy</c>, which shows it only at Completed, and the record's
    /// synthesized <c>PrintMembers</c> and <c>Deconstruct</c>). Every other reader (b3's job, the Decision Record, a read API) uses
    /// <c>CompletedBy</c>; reading <c>StoredCompleter</c> there would name a pending completer as the completer.</summary>
    internal static Pin StoredCompleterPin(ModuleDefinition module) => new(
        StoredCompleterGetter,
        new HashSet<MemberSig>(
            module.GetTypes().Where(t => t.FullName == Row).SelectMany(t => t.Methods).Where(m => m.Name == "Deconstruct").Select(SigOf))
        {
            CompletedByGetter,
            RowPrintMembers,
        },
        CallersMustReference: false,
        OwnType: Writer);

    /// <summary>The methods (full signature) allowed to reference <see cref="BindAsync"/>: the family wizard's commit and completion.</summary>
    /// <remarks>Task 037b b2b (uac-r2 b1+b2a pass 2): the commit, which binds before any write. b2c adds the completion with uac-r2's sign-off.</remarks>
    internal static readonly IReadOnlySet<MemberSig> AllowedBindCallers = new HashSet<MemberSig> { CommitAsync };

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpWizardRunBindingGuardControlFixtures).Assembly.Location);

    internal static List<string> ChainProblems(IReadOnlyList<Reference> references, IReadOnlyList<Pin> pins)
    {
        var problems = new List<string>();
        foreach (var pin in pins)
        {
            var allowed = pin.Callers.Select(c => c.ToString()).ToHashSet(StringComparer.Ordinal);
            problems.AddRange(references
                .Where(r => r.Target == pin.Target.ToString() && !allowed.Contains(r.Source) && r.Outer != pin.OwnType)
                .Select(r => $"{r.Source} references {r.Target} ({r.Opcode}); only {string.Join(", ", allowed)}"
                             + (pin.OwnType is null ? string.Empty : $" and {pin.OwnType} itself") + " may"));
        }

        return problems.Distinct(StringComparer.Ordinal).ToList();
    }

    // =====================================================================================
    // Rule 1, the real assembly (must not fire)
    // =====================================================================================

    [Fact(DisplayName = "IP wizard run binding: the engine question, the run token and the run table are touched only where pinned")]
    public void TheEngineQuestionIsAskedOnlyInsideTheBinding()
    {
        using var module = Bff();
        var references = References(module);
        var pins = PinsOf(module);

        var problems = ChainProblems(references, pins);
        foreach (var pin in pins)
        {
            if (pin.Target.Type != Confirmation)
                problems.AddRange(DeclarationProblems(module, pin.Target, "pinned target"));
            foreach (var caller in pin.Callers)
            {
                problems.AddRange(DeclarationProblems(module, caller, "pinned caller"));
                if (pin.CallersMustReference && !references.Any(r => r.Target == pin.Target.ToString() && r.Source == caller.ToString()))
                    problems.Add($"{caller} never references {pin.Target} (renamed? update the pinned signatures)");
            }
        }

        if (pins.Count == Pins.Count)
            problems.Add($"no type implements {Confirmation} (the fail-closed default is gone? update the guard)");

        Assert.True(problems.Count == 0, "uac-r2 run token item 6 and b2a review K1: run handles are read only by the wizard's run binding "
                                         + "(after its gate) and the preview:\n  " + string.Join("\n  ", problems));
    }

    /// <summary>The types of <c>Spaarke.Rules.Data</c> that may read a run row with <c>IpWizardRunRows</c>: a run id from the right's own filing batch column, its family and status
    /// only, for <c>IpFactAssembly.LinksPending</c>. A new one goes to IP and uac-r2.</summary>
    private static readonly string[] RunRowReaders = [nameof(IpFactPageReader)];

    /// <summary>The outermost types that use the read of the run rows, as a call or a delegate.</summary>
    private static List<string> RunRowUsers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types).Where(r => r.Target.DeclaringType == typeof(IpWizardRunRows) && r.Target.Name == nameof(IpWizardRunRows.ReadAsync))
            .Select(r => IlCallScan.Outermost(r.Caller).Name).Distinct().Order(StringComparer.Ordinal).ToList();

    [Fact(DisplayName = "IP wizard run binding: the library's read of the run table takes three columns and has one listed caller")]
    public void TheLibrarysRunReadIsPinned()
    {
        Assert.Equal(RunRowReaders, RunRowUsers(typeof(Program).Assembly.GetTypes().Concat(RulesDataLibrary.Types)));
        Assert.Equal(["sprk_runid", "sprk_regardingipfamily", "sprk_status"], IpWizardRunRows.Columns);
        Assert.Equal([nameof(IpWizardRunRowsControl)], RunRowUsers([typeof(IpWizardRunRowsControl)]));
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

        Assert.Contains(ChainProblems(references, PinsOf(module)), p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal)
                                                         && p.Contains("::VerifyAsync(", StringComparison.Ordinal)
                                                         && p.Contains($"({opcode})", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "IP wizard run binding guard control (must fire): a run handle or the run table touched outside its pins")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.ConcreteVerify), "VerifyAsync")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.ForeignTokenRead), "TryRead")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.ForeignIssue), "Issue")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.ForeignFind), "FindAsync")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.ForeignStart), "StartAsync")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.ForeignRawStart), "StartRowAsync")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.ForeignBoundRun), ".ctor")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.ForeignProgress), "UpdateProgressAsync")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.ForeignMemberCreate), "CreateAsync")]
    [InlineData(nameof(IpWizardRunBindingGuardControlFixtures.ForeignStoredCompleterRead), "get_StoredCompleter")]
    public void FiresOnAHandleTouchedOutsideItsPins(string fixture, string target)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        Assert.Contains(ChainProblems(references, PinsOf(module)), p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal)
                                                                      && p.Contains($"::{target}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP wizard run binding guard control (must not fire): the pinned type's own use of its run table passes")]
    public void AnOwnTypeReferencePasses()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var pins = Pins.Select(p => p with { OwnType = Fixtures }).ToList();

        Assert.DoesNotContain(ChainProblems(references, pins), p => p.Contains("::FindAsync(", StringComparison.Ordinal)
                                                                      || p.Contains("::StartAsync(", StringComparison.Ordinal)
                                                                      || p.Contains("::TryRead(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP wizard run binding guard control (must not fire): a listed progress caller passes; the job is listed")]
    public void AListedProgressCallerPasses()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var foreign = Sig(Fixtures, nameof(IpWizardRunBindingGuardControlFixtures.ForeignProgress), Writer, Row, "Sprk.Bff.Api.Services.Ip.IpWizardRunProgress");
        var pins = PinsOf(module).Select(p => p.Target == UpdateProgressAsync || p.Target == FindAsync
            ? p with { Callers = new HashSet<MemberSig>(p.Callers) { foreign, Sig(Fixtures, nameof(IpWizardRunBindingGuardControlFixtures.ForeignFind), Writer) } }
            : p).ToList();

        Assert.DoesNotContain(ChainProblems(references, pins), p => p.Contains("::UpdateProgressAsync(", StringComparison.Ordinal)
                                                                      || p.Contains("::FindAsync(", StringComparison.Ordinal));
        Assert.Contains(Pins.Single(p => p.Target == UpdateProgressAsync).Callers, c => c == IpWizardRunJobWriterGuardTests.JobComplete);
        Assert.Contains(Pins.Single(p => p.Target == UpdateProgressAsync).Callers, c => c == IpWizardRunJobWriterGuardTests.JobFail);
    }

    [Fact(DisplayName = "IP wizard run binding guard control (must not fire): reading CompletedBy, not the raw completer, passes")]
    public void ReadingCompletedByPasses()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        Assert.Contains(references, r => r.Source.Contains("::" + nameof(IpWizardRunBindingGuardControlFixtures.CompletedByRead) + "(", StringComparison.Ordinal)
                                         && r.Target == CompletedByGetter.ToString());

        Assert.DoesNotContain(ChainProblems(references, PinsOf(module)),
            p => p.StartsWith($"{Fixtures}::{nameof(IpWizardRunBindingGuardControlFixtures.CompletedByRead)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP wizard run binding: the raw completer pin knows the run row's own readers (the record still declares them)")]
    public void TheStoredCompleterPinListsTheRowsOwnReaders()
    {
        using var module = Bff();
        var pin = StoredCompleterPin(module);

        Assert.Contains(pin.Callers, c => c.Name == "Deconstruct");
        Assert.Contains(References(module), r => r.Target == StoredCompleterGetter.ToString() && r.Source == CompletedByGetter.ToString());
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
        engine.VerifyAsync(System.Guid.Empty, System.Guid.Empty, System.Guid.Empty, System.Guid.Empty, CancellationToken.None);

    internal static Func<System.Guid, System.Guid, System.Guid, System.Guid, CancellationToken, Task<EngineRunConfirmationResult>> VerifyMethodGroup(IEngineRunConfirmation engine) =>
        engine.VerifyAsync;

    internal static Func<Task<EngineRunConfirmationResult>> VerifyInALambda(IEngineRunConfirmation engine) =>
        () => engine.VerifyAsync(System.Guid.Empty, System.Guid.Empty, System.Guid.Empty, System.Guid.Empty, CancellationToken.None);

    internal static Task<IpWizardBindResult> UnlistedBinder(IpWizardRunBinding binding, IpWizardBindRequest request) =>
        binding.BindAsync(request, CancellationToken.None);

    internal static Task<EngineRunConfirmationResult> ConcreteVerify(FixtureConfirmation engine) =>
        engine.VerifyAsync(System.Guid.Empty, System.Guid.Empty, System.Guid.Empty, System.Guid.Empty, CancellationToken.None);

    internal static IpWizardRunTokenPayload? ForeignTokenRead(IpWizardRunTokenProtector tokens) => tokens.TryRead("token");

    internal static string ForeignIssue(IpWizardRunTokenProtector tokens, IpWizardRunTokenPayload payload) => tokens.Issue(payload).Token;

    internal static Task<IpWizardRunRow?> ForeignFind(IpWizardRunWriter runs) => runs.FindAsync(System.Guid.Empty, CancellationToken.None);

    internal static Task<IpWizardRunStartResult> ForeignStart(IpWizardRunWriter runs, IpWizardBoundRun run, IpWizardRunInputs.InputsHash.Canonical inputs) =>
        runs.StartAsync(run, inputs, 1, CancellationToken.None);

    internal static Task<IpWizardRunStartResult> ForeignRawStart(IpWizardRunWriter runs, IpWizardRunStart start) => runs.StartRowAsync(start, CancellationToken.None);

    internal static IpWizardBoundRun ForeignBoundRun(IpWizardRunInputs.InputsHash hash) =>
        new(System.Guid.Empty, System.Guid.Empty, System.Guid.Empty, "paris-filing", hash, System.Guid.Empty, false);

    internal static Guid? ForeignStoredCompleterRead(IpWizardRunRow run) => run.StoredCompleter;

    internal static Guid? CompletedByRead(IpWizardRunRow run) => run.CompletedBy;

    internal static Task ForeignProgress(IpWizardRunWriter runs, IpWizardRunRow run, IpWizardRunProgress progress) => runs.UpdateProgressAsync(run, progress, CancellationToken.None);

    internal static Task<IpWizardMemberCreateResult> ForeignMemberCreate(IpWizardMemberWriter members, IpWizardBoundRun run, IpWizardMemberSpec spec, IpWizardCommitCaller caller) =>
        members.CreateAsync(run, spec, caller, "trace", CancellationToken.None);

    /// <summary>An implementer of the engine question: a call on it is pinned like a call on the interface.</summary>
    internal sealed class FixtureConfirmation : IEngineRunConfirmation
    {
        public Task<EngineRunConfirmationResult> VerifyAsync(System.Guid runId, System.Guid familyId, System.Guid intentId, System.Guid callerSystemUserId, CancellationToken ct) =>
            Task.FromResult(EngineRunConfirmationResult.NotKnown);
    }
}

/// <summary>MUST FIRE: another reader of the run rows, as a delegate. Never run.</summary>
internal static class IpWizardRunRowsControl
{
    internal static Delegate Of() => IpWizardRunRows.ReadAsync;
}
