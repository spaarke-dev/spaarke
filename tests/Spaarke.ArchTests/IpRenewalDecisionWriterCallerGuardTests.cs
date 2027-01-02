using System.Reflection;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 064a (uac-r2 U1; the 063 F3 shape of <see cref="IpRenewalPeriodWriterCallerGuardTests"/>): W5's entry points and
/// their payload factories are pinned, IL scan of <c>Sprk.Bff.Api</c>.
/// <list type="bullet">
/// <item><b>Closure</b> (<c>RecordClosureDecisionAsync</c>, <c>IpRenewalDecisionInput.ForClosure</c>): EMPTY. Rules task 410's engine decision
/// route adds itself under uac-r2 review. That route makes the ONE caller check (Write on the renewal as the caller; the record's confirmed-by
/// equal to that caller); W5 makes none.</item>
/// <item><b>Outcome</b> (<c>RecordOutcomeAsync</c>, <c>IpRenewalDecisionInput.ForOutcome</c>): the engine's close path ONLY
/// (<c>ClosureService.RecordRenewalPaidAsync</c>, rules-engine task 405b under uac-r2's rulings of 2026-12-22), with the engine's Task confirmation
/// (<c>EngineRenewalTaskConfirmation</c>).</item>
/// <item><b>Standing</b> (<c>RecordStandingDecisionAsync</c>, <c>IpRenewalDecisionInput.ForStanding</c>): W3's post-commit hand-off ONLY
/// (<c>IpRenewalPeriodWriter.HandOffStandingAsync</c>; uac-r2 ruling on the 064a stop point, condition 2).</item>
/// <item><b>Standing read</b> (<c>ReadPeriodStandingAsync</c>, rules-engine task 405n under uac-r2's ruling of 2026-12-24): the confirmation of a held renewal
/// item ONLY, through one method (<c>HeldRenewalItem.AskIpAsync</c>). It writes nothing; the answer is for the moment and is not kept.</item>
/// <item><b>Settled</b> (<c>IpRenewalDecisionRules.IsSettled</c>): the judged uses only. It says settled also while the period is stated as closed by mistake, so a new
/// use, of it or of the standing read, is judged for that before it is listed here (plan "close a renewal period by hand", slice S7).</item>
/// <item><b>The standing record</b> (<c>DecisionRecordWriter.WriteIpRenewalDecisionAsync</c>): only <c>IpModule.AddIpModule</c>'s W5 factory,
/// which hands it to W5 as a delegate; W5 reads back and checks what it writes (condition 1).</item>
/// <item><b>Person close</b> (<c>RecordPersonCloseAsync</c>, <c>IpRenewalDecisionInput.ForPersonClose</c>): the close of a period for a person ONLY
/// (<c>IpRenewalByHand.CloseRecordedAsync</c>), after the caller's rights were checked. W5 checks no caller; the entries for a person's change take the question about their Write on the row.</item>
/// <item><b>Correction</b> (<c>RecordCorrectedOutcomeAsync</c>, <c>ForCorrection</c>), and <b>the correction of an untrusted statement</b>
/// (<c>RecordOutcomeOfUntrustedStatementAsync</c>, <c>ForUntrustedStatement</c>): the true outcome for a person ONLY (<c>IpRenewalByHand.TrueOutcomeRecordedAsync</c>),
/// after the same check of the caller; the second behind the IP Administrator role as well. Two entries, so neither takes what is the other's.</item>
/// <item><b>A changed decision</b> (<c>RecordDecisionChangeAsync</c>, <c>IpRenewalDecisionInput.ForDecisionChange</c>): the change of a decision for a person
/// ONLY (<c>IpRenewalByHand.WriteChangeAsync</c>), after the same check of the caller.</item>
/// <item><b>The look</b> (<c>LookAsync</c>, which writes nothing): the same class ONLY. It reads as the application, so its caller has decided who may ask.</item>
/// <item><b>What a change would be judged by</b> (<c>DecisionChangeGroundAsync</c>) and <b>the instruction for a person</b> (<c>InstructionLookAsync</c>), which write nothing:
/// the routes of a decision for a person ONLY, after the same check of the caller; the second asks about the records above the right itself.</item>
/// </list>
/// <para><c>InteractiveRulesService</c> is NEVER listed. The payload has one private constructor, reached only from its seven
/// factories (<c>newobj</c> scan; three build it in one private method); only the seven entry points reach <c>WriteAsync</c>, only that reaches <c>WriteUnderLeaseAsync</c>, and only
/// that writes Dataverse or reaches the Will-lapse seam.</para>
/// Enforced by: this guard, with must-fire controls (a call, an await, a method group, a lambda, for each entry and factory; a second
/// construction site; a new member reaching the internal path) and must-not-fire controls (an allowed caller, a name only, the real shape, the
/// real assembly). Not covered: reflection and <c>dynamic</c> (code review).
/// </summary>
public class IpRenewalDecisionWriterCallerGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    internal const string Writer = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter";
    internal const string Input = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionInput";

    /// <summary>Whether the person holds Write on the row now: what the four entries for a person's change take, and ask under the lease.</summary>
    internal const string MayWrite = "System.Func`2<System.Threading.CancellationToken,System.Threading.Tasks.Task`1<System.Boolean>>";

    internal static readonly MemberSig ClosureEntry = Sig(Writer, "RecordClosureDecisionAsync", Input, Ct);
    internal static readonly MemberSig OutcomeEntry = Sig(Writer, "RecordOutcomeAsync", Input, Ct);
    internal static readonly MemberSig StandingEntry = Sig(Writer, "RecordStandingDecisionAsync", Input, Ct);
    internal static readonly MemberSig StandingRead = Sig(Writer, "ReadPeriodStandingAsync", "System.Guid", "System.Guid", "System.Int32", Ct);
    internal static readonly MemberSig ForStanding = Sig(Input, "ForStanding", "System.Guid");
    internal static readonly MemberSig StandingRecordEntry = Sig(
        "Sprk.Bff.Api.Services.Signals.DecisionRecordWriter", "WriteIpRenewalDecisionAsync", "Sprk.Bff.Api.Services.Signals.IpRenewalDecisionRecordRequest", Ct);
    internal static readonly MemberSig ForClosure = Sig(Input, "ForClosure", "System.Guid", "System.String", "System.Guid", "System.String", "System.DateTimeOffset");
    internal static readonly MemberSig ForOutcome = Sig(Input, "ForOutcome", "System.Guid", "System.DateOnly", "System.Guid", "System.DateTimeOffset");
    internal static readonly MemberSig PersonCloseEntry = Sig(Writer, "RecordPersonCloseAsync", Input, MayWrite, Ct);
    internal static readonly MemberSig CorrectionEntry = Sig(Writer, "RecordCorrectedOutcomeAsync", Input, MayWrite, Ct);
    internal static readonly MemberSig ForPersonClose = Sig(Input, "ForPersonClose", "System.Guid", "System.String", "System.Guid", "System.String");
    internal static readonly MemberSig ForCorrection =
        Sig(Input, "ForCorrection", "System.Guid", "System.String", "System.Guid", "System.Guid", "System.String", "System.String");
    internal static readonly MemberSig UntrustedEntry = Sig(Writer, "RecordOutcomeOfUntrustedStatementAsync", Input, MayWrite, Ct);
    internal static readonly MemberSig ForUntrusted =
        Sig(Input, "ForUntrustedStatement", "System.Guid", "System.String", "System.Guid", "System.Guid", "System.String", "System.String");
    internal static readonly MemberSig DecisionChangeEntry = Sig(Writer, "RecordDecisionChangeAsync", Input, MayWrite, Ct);
    internal static readonly MemberSig ForDecisionChange =
        Sig(Input, "ForDecisionChange", "System.Guid", "System.String", "System.Guid", "System.String", "System.String");
    internal static readonly MemberSig ByHand = Sig(
        Input, "ByHand", "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionEntry", "System.Guid", "System.String",
        "System.Collections.Generic.IReadOnlyList`1<System.String>", "System.Guid", "System.String", "System.Nullable`1<System.Guid>", "System.String");
    internal static readonly MemberSig InputConstructor = Sig(Input, ".ctor");

    /// <summary>Rules task 410's engine decision route adds itself here under uac-r2 review; nothing else.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedClosureCallers = new HashSet<MemberSig>();

    /// <summary>The close of a period for a person, after its access check and its Decision Record; nothing else.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedPersonCloseCallers = new HashSet<MemberSig> { IpPeriodCloseCallerGuardTests.CloseRecorded };

    /// <summary>The change of a period's decision for a person, after its access check; nothing else.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedDecisionChangeCallers = new HashSet<MemberSig>
    {
        Sig("Sprk.Bff.Api.Services.Ip.IpRenewalByHand", "WriteChangeAsync", "Sprk.Bff.Api.Services.Ip.IpRenewalByHand/Caller",
            "Sprk.Bff.Api.Services.Ip.IpRenewalByHand/DecisionRequest", "System.Boolean"),
    };

    private static readonly MemberSig Look = Sig(Writer, "LookAsync", "System.Guid", "System.Guid", Ct);

    private const string LookOfARow = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalLook";
    private static readonly MemberSig ChangeGround = Sig(Writer, "DecisionChangeGroundAsync", LookOfARow, "System.Guid", Ct);
    private static readonly MemberSig InstructionLook = Sig(Writer, "InstructionLookAsync", LookOfARow, "System.Guid", Ct);

    private static readonly MemberSig PreviewDecision =
        Sig("Sprk.Bff.Api.Services.Ip.IpRenewalByHand", "PreviewDecisionAsync", "System.Guid", "System.String", "System.String", Ct);
    private static readonly MemberSig ChangeDecision = Sig("Sprk.Bff.Api.Services.Ip.IpRenewalByHand", "ChangeDecisionAsync",
        "System.Guid", "System.Text.Json.JsonElement", "System.String", "System.String", Ct);

    /// <summary>What a change would be judged by: the form of a decision and its change, each after the access check.</summary>
    private static readonly IReadOnlySet<MemberSig> AllowedChangeGroundCallers = new HashSet<MemberSig> { PreviewDecision, ChangeDecision };

    /// <summary>The instruction: the one method that asks whether the person may read the records it comes from.</summary>
    private static readonly IReadOnlySet<MemberSig> AllowedInstructionLookCallers = new HashSet<MemberSig>
    {
        Sig("Sprk.Bff.Api.Services.Ip.IpRenewalByHand", "InstructionNoticeAsync", "Sprk.Bff.Api.Services.Ip.IpRenewalByHand/Caller", LookOfARow, Ct),
    };

    /// <summary>W5's look at a row for a person: the close, the statement of a mistake, the true outcome, the change of a decision, what their forms show, and what stands
    /// after a refusal or after a write whose end is not clear,
    /// each after the access check; nothing else.</summary>
    private static readonly IReadOnlySet<MemberSig> AllowedLookCallers = new HashSet<MemberSig>
    {
        IpPeriodCloseCallerGuardTests.CloseRoute,
        Sig("Sprk.Bff.Api.Services.Ip.IpRenewalByHand", "PreviewCloseAsync", "System.Guid", "System.String", "System.String", Ct),
        IpPeriodCloseCallerGuardTests.MistakeRoute,
        IpPeriodCloseCallerGuardTests.TrueOutcomeStep,
        PreviewDecision,
        ChangeDecision,
        Sig("Sprk.Bff.Api.Services.Ip.IpRenewalByHand", "LookAgainAsync", "Sprk.Bff.Api.Services.Ip.IpRenewalByHand/Caller",
            "Sprk.Bff.Api.Services.Ip.IpRenewalByHand/DecisionRequest"),
        Sig("Sprk.Bff.Api.Services.Ip.IpRenewalByHand", "PreviewMistakeAsync", "System.Guid", "System.String", "System.String", Ct),
        Sig("Sprk.Bff.Api.Services.Ip.IpRenewalByHand", "AfterARefusalAsync", "System.String", "Sprk.Bff.Api.Services.Ip.Renewals.IpTrueOutcomeFacts",
            "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRow", "Sprk.Bff.Api.Services.Ip.IpRenewalByHand/Caller"),
    };

    /// <summary>The true outcome for a person, after its access check and its Decision Record, for both entries; nothing else.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedCorrectionCallers = new HashSet<MemberSig> { IpPeriodCloseCallerGuardTests.TrueOutcomeRecorded };

    /// <summary>The engine's close path (rules-engine task 405b), after the closure record is completed, and nothing else.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedOutcomeCallers = new HashSet<MemberSig>
    {
        Sig("Sprk.Bff.Api.Services.Rules.Closures.ClosureService", "RecordRenewalPaidAsync",
            "Sprk.Bff.Api.Services.Rules.Closures.ClosureService/RenewalClose", Ct),
    };

    /// <summary>The standing entry and its factory: W3's post-commit hand-off, and nothing else (condition 2).</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedStandingCallers = new HashSet<MemberSig> { IpRenewalPeriodWriterCallerGuardTests.HandOffStanding };

    /// <summary>
    /// How a period stands now, without writing: the one method of the held item's comparison that asks, for a person's confirmation of an item whose own plan
    /// carries the period's two alternatives, and nothing else (uac-r2, 2026-12-24).
    /// </summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedStandingReadCallers = new HashSet<MemberSig>
    {
        Sig("Sprk.Bff.Api.Services.Rules.Evaluation.HeldRenewalItem", "AskIpAsync", Writer, Ct),
    };

    private static readonly MemberSig Settled = Sig(
        "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRules", "IsSettled", "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRow",
        "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalRightStatus");

    /// <summary>
    /// The uses of "settled" that were judged for a period stated as closed by mistake: neither asks the statements, because neither opens the period again.
    /// W5's classification of a period: no decision, standing instruction or new period follows from it, and only the true outcome is written. The engine's read of a
    /// row: no Task of the period is made or kept; the Task that asks for the correction comes from the statement's own raise.
    /// </summary>
    private static readonly IReadOnlySet<MemberSig> AllowedSettledCallers = new HashSet<MemberSig>
    {
        Sig("Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRules", "PeriodStandingOf", "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRow", "System.Guid",
            "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalRightStatus", "System.String", "System.Boolean"),
        Sig("Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalRowReader", "StateOf", "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRow",
            "System.Nullable`1<System.Int32>"),
    };

    /// <summary>The standing record's writer entry: the W5 factory in <c>IpModule.AddIpModule</c> (its lambdas count as that method), and nothing else.</summary>
    internal static readonly IReadOnlySet<MemberSig> AllowedStandingRecordCallers = new HashSet<MemberSig>
    {
        Sig("Sprk.Bff.Api.Infrastructure.DI.IpModule", "AddIpModule", "Microsoft.Extensions.DependencyInjection.IServiceCollection"),
    };

    /// <summary>W5's internal path, by member NAME, and the members allowed to reach each, by full signature.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlySet<MemberSig>> InternalPath(string writer, string input, string ct)
    {
        var closure = Sig(writer, "RecordClosureDecisionAsync", input, ct);
        var outcome = Sig(writer, "RecordOutcomeAsync", input, ct);
        var standing = Sig(writer, "RecordStandingDecisionAsync", input, ct);
        var personClose = Sig(writer, "RecordPersonCloseAsync", input, MayWrite, ct);
        var correction = Sig(writer, "RecordCorrectedOutcomeAsync", input, MayWrite, ct);
        var untrusted = Sig(writer, "RecordOutcomeOfUntrustedStatementAsync", input, MayWrite, ct);
        var change = Sig(writer, "RecordDecisionChangeAsync", input, MayWrite, ct);
        var write = Sig(writer, "WriteAsync", input, MayWrite, ct);
        var underLease = Sig(writer, "WriteUnderLeaseAsync", input, MayWrite, "System.Guid", "System.String", ct); // 064a review 2: the lease token
        return new Dictionary<string, IReadOnlySet<MemberSig>>(StringComparer.Ordinal)
        {
            ["WriteAsync"] = new HashSet<MemberSig> { closure, outcome, standing, personClose, correction, untrusted, change },
            ["WriteUnderLeaseAsync"] = new HashSet<MemberSig> { write },
            ["WillLapseStageMove"] = new HashSet<MemberSig> { underLease },
            [IpRenewalPeriodWriterCallerGuardTests.WriteTransaction] = new HashSet<MemberSig> { underLease },
        };
    }

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpRenewalDecisionGuardControlFixtures).Assembly.Location);

    private const string Fixtures = "Spaarke.ArchTests.IpRenewalDecisionGuardControlFixtures";

    // =====================================================================================
    // The real assembly (must not fire)
    // =====================================================================================

    public static TheoryData<string> Pins
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var pin in PinNames)
                data.Add(pin);
            return data;
        }
    }

    private static readonly string[] PinNames =
    [
        "closure entry", "closure factory", "outcome entry", "outcome factory", "standing entry", "standing factory", "standing read", "standing record",
        "person close entry", "person close factory", "correction entry", "correction factory",
        "untrusted correction entry", "untrusted correction factory", "decision change entry", "decision change factory",
    ];

    /// <summary>The pins no method may call yet. The change that adds the caller takes its pin off this list.</summary>
    private static readonly string[] EmptyPins =
        ["closure entry", "closure factory"];

    private static (MemberSig Target, IReadOnlySet<MemberSig> Allowed) PinOf(string pin) => pin switch
    {
        "closure entry" => (ClosureEntry, AllowedClosureCallers),
        "closure factory" => (ForClosure, AllowedClosureCallers),
        "outcome entry" => (OutcomeEntry, AllowedOutcomeCallers),
        "outcome factory" => (ForOutcome, AllowedOutcomeCallers),
        "standing entry" => (StandingEntry, AllowedStandingCallers),
        "standing factory" => (ForStanding, AllowedStandingCallers),
        "standing read" => (StandingRead, AllowedStandingReadCallers),
        "standing record" => (StandingRecordEntry, AllowedStandingRecordCallers),
        "person close entry" => (PersonCloseEntry, AllowedPersonCloseCallers),
        "person close factory" => (ForPersonClose, AllowedPersonCloseCallers),
        "correction entry" => (CorrectionEntry, AllowedCorrectionCallers),
        "correction factory" => (ForCorrection, AllowedCorrectionCallers),
        "untrusted correction entry" => (UntrustedEntry, AllowedCorrectionCallers),
        "untrusted correction factory" => (ForUntrusted, AllowedCorrectionCallers),
        "decision change entry" => (DecisionChangeEntry, AllowedDecisionChangeCallers),
        "decision change factory" => (ForDecisionChange, AllowedDecisionChangeCallers),
        _ => throw new ArgumentOutOfRangeException(nameof(pin)),
    };

    [Theory(DisplayName = "IP renewal W5: no BFF method calls a pinned entry point or factory outside its allow-list")]
    [MemberData(nameof(Pins))]
    public void EachPinIsCalledOnlyByItsAllowList(string pin)
    {
        using var module = Bff();
        var (target, allowed) = PinOf(pin);

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), target, allowed, callers: module);
        problems.AddRange(DeclarationProblems(module, target, "pinned target"));

        Assert.True(problems.Count == 0, $"uac-r2 U1: W5's {pin} is app-only and takes no principal; a caller is added only under uac-r2 review "
                                         + "(rules task 410's route; never InteractiveRulesService):\n  "
                                         + string.Join("\n  ", problems));
        if (EmptyPins.Contains(pin))
            Assert.Empty(allowed);
        else
            Assert.Single(allowed);
        Assert.DoesNotContain(allowed, a => a.Name == "CommitAsync");
    }

    [Theory(DisplayName = "IP renewal W5: each of its looks, read as the application, is taken only by the routes that checked the caller; the control fires")]
    [InlineData("the row", nameof(IpRenewalDecisionGuardControlFixtures.LookLambda))]
    [InlineData("the ground of a change", nameof(IpRenewalDecisionGuardControlFixtures.ChangeGroundLambda))]
    [InlineData("the instruction", nameof(IpRenewalDecisionGuardControlFixtures.InstructionLookLambda))]
    public void EachLookIsTakenOnlyAfterAnAccessCheck(string look, string control)
    {
        var (target, allowed) = look switch
        {
            "the row" => (Look, AllowedLookCallers),
            "the ground of a change" => (ChangeGround, AllowedChangeGroundCallers),
            "the instruction" => (InstructionLook, AllowedInstructionLookCallers),
            _ => throw new ArgumentOutOfRangeException(nameof(look)),
        };
        using var module = Bff();
        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), target, allowed, callers: module);
        problems.AddRange(DeclarationProblems(module, target, "pinned target"));
        Assert.True(problems.Count == 0, "W5's look checks no caller:\n  " + string.Join("\n  ", problems));

        using var controls = Controls();
        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(controls).Where(r => r.Outer == Fixtures).ToList(), target, allowed),
            p => p.StartsWith($"{Fixtures}::{control}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP renewal W5: whether a period is settled is asked only where a period stated as closed by mistake was judged; the controls fire")]
    public void SettledIsAskedOnlyByTheJudgedUses()
    {
        using var module = Bff();
        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), Settled, AllowedSettledCallers, callers: module);
        problems.AddRange(DeclarationProblems(module, Settled, "pinned target"));
        Assert.True(problems.Count == 0, "Settled is said also while a statement says that the period was closed by mistake. Judge what that means for the new use, "
                                         + "and whether it asks IpClosedByMistakeReader, before it is listed:\n  " + string.Join("\n  ", problems));

        using var controls = Controls();
        var references = References(controls).Where(r => r.Outer == Fixtures).ToList();
        string[] Fired(IReadOnlySet<MemberSig> allowed) => [.. IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, Settled, allowed)
            .Select(p => p[(Fixtures.Length + 2)..p.IndexOf('(', StringComparison.Ordinal)]).Order(StringComparer.Ordinal)];
        // Must fire: a call, a lambda and a method group. Must not: the name only, and a use that is listed.
        Assert.Equal(
            new[] { nameof(IpRenewalDecisionGuardControlFixtures.SettledCall), nameof(IpRenewalDecisionGuardControlFixtures.SettledLambda),
                nameof(IpRenewalDecisionGuardControlFixtures.SettledMethodGroup) }, Fired(AllowedSettledCallers));
        var listed = Sig(Fixtures, nameof(IpRenewalDecisionGuardControlFixtures.SettledCall), "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRow",
            "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalRightStatus");
        Assert.DoesNotContain(nameof(IpRenewalDecisionGuardControlFixtures.SettledCall), Fired(new HashSet<MemberSig> { listed }));
    }

    [Fact(DisplayName = "IP renewal W5: the payload is constructed only inside its factories")]
    public void ThePayloadIsConstructedOnlyInsideTheFactories()
    {
        using var module = Bff();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
            References(module), InputConstructor, new HashSet<MemberSig> { ForClosure, ForOutcome, ForStanding, ForDecisionChange, ByHand }, callers: module);
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
            References(module), ByHand, new HashSet<MemberSig> { ForPersonClose, ForCorrection, ForUntrusted }, callers: module));

        Assert.True(problems.Count == 0, "uac-r2 U1: IpRenewalDecisionInput is built only by its seven factories:\n  "
                                         + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP renewal W5: only the seven entry points reach the internal write path")]
    public void OnlyTheEntryPointsReachTheInternalPath()
    {
        using var module = Bff();

        var problems = IpRenewalPeriodWriterCallerGuardTests.InternalPathProblems(References(module), Writer, InternalPath(Writer, Input, Ct));

        Assert.True(problems.Count == 0, "uac-r2 U1: W5's write path is reached only through its pinned entry points:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP renewal W5: the payload has one private constructor and seven factories; the writer is sealed, has no interface and no subclass")]
    public void ThePayloadAndTheWriterCannotBeReachedAnotherWay()
    {
        var input = typeof(IpRenewalDecisionInput);
        var constructors = input.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.Single(constructors);
        Assert.True(constructors[0].IsPrivate);
        Assert.Empty(constructors[0].GetParameters());
        Assert.True(input.IsSealed);
        Assert.Null(input.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        var builders = input.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Where(m => m.ReturnType == input).ToList();
        Assert.Equal(new[] { "ForClosure", "ForCorrection", "ForDecisionChange", "ForOutcome", "ForPersonClose", "ForStanding", "ForUntrustedStatement" },
            builders.Where(m => !m.IsPrivate).Select(m => m.Name).Order());
        Assert.Equal(new[] { "ByHand" }, builders.Where(m => m.IsPrivate).Select(m => m.Name));

        var writer = typeof(IpRenewalDecisionWriter);
        Assert.True(writer.IsSealed);
        Assert.Empty(writer.GetInterfaces());
        Assert.DoesNotContain(typeof(Program).Assembly.GetTypes(), t => t != writer && writer.IsAssignableFrom(t));
    }

    // =====================================================================================
    // Controls
    // =====================================================================================

    [Theory(DisplayName = "IP renewal W5 guard control (must fire): each pin called outside its allow-list, as a call, an await, a method group, a lambda")]
    [InlineData("closure entry", nameof(IpRenewalDecisionGuardControlFixtures.ClosureCall))]
    [InlineData("closure entry", nameof(IpRenewalDecisionGuardControlFixtures.ClosureAwait))]
    [InlineData("closure entry", nameof(IpRenewalDecisionGuardControlFixtures.ClosureMethodGroup))]
    [InlineData("outcome entry", nameof(IpRenewalDecisionGuardControlFixtures.OutcomeLambda))]
    [InlineData("outcome entry", nameof(IpRenewalDecisionGuardControlFixtures.OutcomeMethodGroup))]
    [InlineData("closure factory", nameof(IpRenewalDecisionGuardControlFixtures.BuildClosure))]
    [InlineData("outcome factory", nameof(IpRenewalDecisionGuardControlFixtures.BuildOutcomeLambda))]
    [InlineData("standing entry", nameof(IpRenewalDecisionGuardControlFixtures.StandingCall))]
    [InlineData("standing entry", nameof(IpRenewalDecisionGuardControlFixtures.StandingMethodGroup))]
    [InlineData("standing factory", nameof(IpRenewalDecisionGuardControlFixtures.BuildStanding))]
    [InlineData("standing read", nameof(IpRenewalDecisionGuardControlFixtures.StandingReadCall))]
    [InlineData("standing read", nameof(IpRenewalDecisionGuardControlFixtures.StandingReadLambda))]
    [InlineData("standing read", nameof(IpRenewalDecisionGuardControlFixtures.StandingReadMethodGroup))]
    [InlineData("standing record", nameof(IpRenewalDecisionGuardControlFixtures.StandingRecordMethodGroup))]
    [InlineData("standing record", nameof(IpRenewalDecisionGuardControlFixtures.StandingRecordLambda))]
    [InlineData("person close entry", nameof(IpRenewalDecisionGuardControlFixtures.PersonCloseCall))]
    [InlineData("person close entry", nameof(IpRenewalDecisionGuardControlFixtures.PersonCloseMethodGroup))]
    [InlineData("person close factory", nameof(IpRenewalDecisionGuardControlFixtures.BuildPersonClose))]
    [InlineData("correction entry", nameof(IpRenewalDecisionGuardControlFixtures.CorrectionAwait))]
    [InlineData("correction entry", nameof(IpRenewalDecisionGuardControlFixtures.CorrectionLambda))]
    [InlineData("correction factory", nameof(IpRenewalDecisionGuardControlFixtures.BuildCorrectionLambda))]
    [InlineData("untrusted correction entry", nameof(IpRenewalDecisionGuardControlFixtures.UntrustedCall))]
    [InlineData("untrusted correction factory", nameof(IpRenewalDecisionGuardControlFixtures.BuildUntrustedLambda))]
    [InlineData("decision change entry", nameof(IpRenewalDecisionGuardControlFixtures.ChangeCall))]
    [InlineData("decision change entry", nameof(IpRenewalDecisionGuardControlFixtures.ChangeMethodGroup))]
    [InlineData("decision change factory", nameof(IpRenewalDecisionGuardControlFixtures.BuildChangeLambda))]
    public void FiresOutsideTheAllowList(string pin, string fixture)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var (target, allowed) = PinOf(pin);

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, allowed),
            p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP renewal W5 guard control (must not fire): an allowed caller passes; a method that only names the targets does not fire")]
    public void AnAllowedCallerPasses_AndANameOnlyDoesNotFire()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new HashSet<MemberSig> { Sig(Fixtures, nameof(IpRenewalDecisionGuardControlFixtures.ClosureCall), Writer, Input) };

        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, ClosureEntry, allowed, callers: module),
            p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalDecisionGuardControlFixtures.ClosureCall)}(", StringComparison.Ordinal));
        foreach (var pin in PinNames)
        {
            var (target, none) = PinOf(pin);
            Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, none),
                p => p.StartsWith($"{Fixtures}::{nameof(IpRenewalDecisionGuardControlFixtures.NameOnly)}(", StringComparison.Ordinal));
        }
    }

    [Fact(DisplayName = "IP renewal W5 guard control (must fire): a new writer member that reaches the internal path; the real shape passes")]
    public void FiresOnANewMemberReachingTheInternalPath()
    {
        using var module = Controls();
        var problems = IpRenewalPeriodWriterCallerGuardTests.InternalPathProblems(
            References(module).ToList(), DecisionWriterLookalike, InternalPath(DecisionWriterLookalike, InputLookalike, Ct));

        Assert.Contains(problems, p => p.StartsWith($"{DecisionWriterLookalike}::{nameof(IpRenewalDecisionWriterLookalike.Bypass)}(", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith($"{DecisionWriterLookalike}::{nameof(IpRenewalDecisionWriterLookalike.DirectWrite)}(", StringComparison.Ordinal));
        Assert.Equal(2, problems.Count);
    }

    private const string DecisionWriterLookalike = "Spaarke.ArchTests.IpRenewalDecisionWriterLookalike";
    private const string InputLookalike = "Spaarke.ArchTests.IpRenewalDecisionInputLookalike";

    // =====================================================================================
    // The one keyed-id helper (uac-r2 O-2): no second copy of the format strings
    // =====================================================================================

    private static readonly Regex KeyFormat = new(@"renewal-(?:close-|mistake-|true-outcome-|decision-)?dr-", RegexOptions.CultureInvariant);

    internal static List<string> KeyFormatCopies(IReadOnlyDictionary<string, string> code) =>
        code.Where(kv => KeyFormat.IsMatch(kv.Value)
                         && !kv.Key.Replace('\\', '/').EndsWith("Services/Ip/Renewals/IpRenewalDecisionKey.cs", StringComparison.Ordinal))
            .Select(kv => kv.Key).ToList();

    [Fact(DisplayName = "IP renewal W5 (uac-r2 O-2): the renewal decision record key formats live only in IpRenewalDecisionKey; controls fire and pass")]
    public void TheKeyFormatsLiveInOneHelper()
    {
        var code = SourceScan.ServerSourceFiles().ToDictionary(f => f, f => SourceScan.CodeText(File.ReadAllLines(f)), StringComparer.Ordinal);
        Assert.Empty(KeyFormatCopies(code));

        Assert.Single(KeyFormatCopies(new Dictionary<string, string>
        {
            ["src/server/api/Sprk.Bff.Api/Services/Rules/X.cs"] = "var k = $\"rules-renewal-dr-sprk_iprenewal-{id}-{d}\";",
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalDecisionKey.cs"] = "const string P = \"rules-renewal-dr-sprk_iprenewal-\";",
        }));

        // A person's close, its correction, the true outcome and a changed decision have prefixes of their own, each in the helper and in no other file.
        var helper = code.Single(f => f.Key.Replace('\\', '/').EndsWith("Services/Ip/Renewals/IpRenewalDecisionKey.cs", StringComparison.Ordinal)).Value;
        foreach (var prefix in new[] { "ip-renewal-close-dr-", "ip-renewal-mistake-dr-", "ip-renewal-true-outcome-dr-", "ip-renewal-decision-dr-" })
        {
            Assert.Contains(prefix, helper, StringComparison.Ordinal);
            Assert.Single(KeyFormatCopies(new Dictionary<string, string> { ["src/server/api/Sprk.Bff.Api/Services/Rules/X.cs"] = $"var k = \"{prefix}\" + id;" }));
        }

        Assert.Empty(KeyFormatCopies(new Dictionary<string, string> { ["src/server/api/Sprk.Bff.Api/Services/Rules/X.cs"] = "var c = \"ip-renewal-close-paid-other\";" }));
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpRenewalDecisionWriterCallerGuardTests"/>: never called (they live in the test assembly).</summary>
internal static class IpRenewalDecisionGuardControlFixtures
{
    internal static Task<IpRenewalWriteResult> ClosureCall(IpRenewalDecisionWriter writer, IpRenewalDecisionInput input) =>
        writer.RecordClosureDecisionAsync(input, CancellationToken.None);

    internal static async Task<bool> ClosureAwait(IpRenewalDecisionWriter writer, IpRenewalDecisionInput input, CancellationToken ct) =>
        (await writer.RecordClosureDecisionAsync(input, ct).ConfigureAwait(false)).Outcome == IpRenewalWriteOutcome.Written;

    internal static Func<IpRenewalDecisionInput, CancellationToken, Task<IpRenewalWriteResult>> ClosureMethodGroup(IpRenewalDecisionWriter writer) =>
        writer.RecordClosureDecisionAsync;

    internal static Func<Task<IpRenewalWriteResult>> OutcomeLambda(IpRenewalDecisionWriter writer, IpRenewalDecisionInput input) =>
        () => writer.RecordOutcomeAsync(input, CancellationToken.None);

    internal static Func<IpRenewalDecisionInput, CancellationToken, Task<IpRenewalWriteResult>> OutcomeMethodGroup(IpRenewalDecisionWriter writer) =>
        writer.RecordOutcomeAsync;

    internal static IpRenewalDecisionInput BuildClosure(Guid renewal) =>
        IpRenewalDecisionInput.ForClosure(renewal, IpRenewalDecisionKey.Pay, Guid.NewGuid(), null, DateTimeOffset.UtcNow);

    internal static Func<IpRenewalDecisionInput> BuildOutcomeLambda(Guid renewal) =>
        () => IpRenewalDecisionInput.ForOutcome(renewal, new DateOnly(2026, 1, 1), Guid.NewGuid(), DateTimeOffset.UtcNow);

    internal static Task<IpRenewalWriteResult> StandingCall(IpRenewalDecisionWriter writer, Guid renewal) =>
        writer.RecordStandingDecisionAsync(IpRenewalDecisionInput.ForStanding(renewal), CancellationToken.None);

    internal static Func<IpRenewalDecisionInput, CancellationToken, Task<IpRenewalWriteResult>> StandingMethodGroup(IpRenewalDecisionWriter writer) =>
        writer.RecordStandingDecisionAsync;

    internal static IpRenewalDecisionInput BuildStanding(Guid renewal) => IpRenewalDecisionInput.ForStanding(renewal);

    internal static bool SettledCall(IpRenewalDecisionRow row, IpRenewalRightStatus right) => IpRenewalDecisionRules.IsSettled(row, right);

    internal static Func<IpRenewalDecisionRow, bool> SettledLambda(IpRenewalRightStatus right) => row => IpRenewalDecisionRules.IsSettled(row, right);

    internal static Func<IpRenewalDecisionRow, IpRenewalRightStatus, bool> SettledMethodGroup() => IpRenewalDecisionRules.IsSettled;

    internal static Task<IpRenewalStandingAnswer> StandingReadCall(IpRenewalDecisionWriter writer, Guid id) =>
        writer.ReadPeriodStandingAsync(id, id, 1, CancellationToken.None);

    internal static Func<Task<IpRenewalStandingAnswer>> StandingReadLambda(IpRenewalDecisionWriter writer, Guid id) =>
        () => writer.ReadPeriodStandingAsync(id, id, 1, CancellationToken.None);

    internal static Func<Guid, Guid, int, CancellationToken, Task<IpRenewalStandingAnswer>> StandingReadMethodGroup(IpRenewalDecisionWriter writer) =>
        writer.ReadPeriodStandingAsync;

    internal static Func<Sprk.Bff.Api.Services.Signals.IpRenewalDecisionRecordRequest, CancellationToken, Task<Sprk.Bff.Api.Services.Signals.DecisionRecordWriteResult>>
        StandingRecordMethodGroup(Sprk.Bff.Api.Services.Signals.DecisionRecordWriter records) => records.WriteIpRenewalDecisionAsync;

    internal static Func<Sprk.Bff.Api.Services.Signals.IpRenewalDecisionRecordRequest, CancellationToken, Task>
        StandingRecordLambda(Sprk.Bff.Api.Services.Signals.DecisionRecordWriter records) => (r, ct) => records.WriteIpRenewalDecisionAsync(r, ct);

    internal static Task<IpRenewalWriteResult> PersonCloseCall(IpRenewalDecisionWriter writer, IpRenewalDecisionInput input) =>
        writer.RecordPersonCloseAsync(input, _ => Task.FromResult(true), CancellationToken.None);

    internal static Func<IpRenewalDecisionInput, Func<CancellationToken, Task<bool>>, CancellationToken, Task<IpRenewalWriteResult>> PersonCloseMethodGroup(IpRenewalDecisionWriter writer) =>
        writer.RecordPersonCloseAsync;

    internal static IpRenewalDecisionInput BuildPersonClose(Guid id) =>
        IpRenewalDecisionInput.ForPersonClose(id, IpRenewalDecisionKey.OutcomeNotPayable, id, "1");

    internal static async Task<bool> CorrectionAwait(IpRenewalDecisionWriter writer, IpRenewalDecisionInput input, CancellationToken ct) =>
        (await writer.RecordCorrectedOutcomeAsync(input, _ => Task.FromResult(true), ct).ConfigureAwait(false)).Outcome == IpRenewalWriteOutcome.Written;

    internal static Func<Task<IpRenewalWriteResult>> CorrectionLambda(IpRenewalDecisionWriter writer, IpRenewalDecisionInput input) =>
        () => writer.RecordCorrectedOutcomeAsync(input, _ => Task.FromResult(true), CancellationToken.None);

    internal static Func<IpRenewalDecisionInput> BuildCorrectionLambda(Guid id) =>
        () => IpRenewalDecisionInput.ForCorrection(id, IpRenewalDecisionKey.OutcomePaid, id, id, "why", "1");

    internal static Task<IpRenewalWriteResult> UntrustedCall(IpRenewalDecisionWriter writer, IpRenewalDecisionInput input) =>
        writer.RecordOutcomeOfUntrustedStatementAsync(input, _ => Task.FromResult(true), CancellationToken.None);

    internal static Func<IpRenewalDecisionInput> BuildUntrustedLambda(Guid id) =>
        () => IpRenewalDecisionInput.ForUntrustedStatement(id, IpRenewalDecisionKey.OutcomePaid, id, id, "why", "1");

    internal static Task<IpRenewalWriteResult> ChangeCall(IpRenewalDecisionWriter writer, IpRenewalDecisionInput input) =>
        writer.RecordDecisionChangeAsync(input, _ => Task.FromResult(true), CancellationToken.None);

    internal static Func<IpRenewalDecisionInput, Func<CancellationToken, Task<bool>>, CancellationToken, Task<IpRenewalWriteResult>> ChangeMethodGroup(IpRenewalDecisionWriter writer) =>
        writer.RecordDecisionChangeAsync;

    internal static Func<IpRenewalDecisionInput> BuildChangeLambda(Guid id) =>
        () => IpRenewalDecisionInput.ForDecisionChange(id, IpRenewalDecisionKey.Pay, id, null, "1");

    internal static Func<Task<IpRenewalLook>> LookLambda(IpRenewalDecisionWriter writer, Guid id) => () => writer.LookAsync(id, id, CancellationToken.None);

    internal static Func<Task<IpDecisionChangeGround>> ChangeGroundLambda(IpRenewalDecisionWriter writer, IpRenewalLook look, Guid id) =>
        () => writer.DecisionChangeGroundAsync(look, id, CancellationToken.None);

    internal static Func<Task<IpInstructionLook>> InstructionLookLambda(IpRenewalDecisionWriter writer, IpRenewalLook look, Guid id) =>
        () => writer.InstructionLookAsync(look, id, CancellationToken.None);

    internal static string NameOnly() =>
        nameof(IpRenewalDecisionWriter.RecordPersonCloseAsync) + nameof(IpRenewalDecisionWriter.RecordCorrectedOutcomeAsync)
        + nameof(IpRenewalDecisionInput.ForPersonClose) + nameof(IpRenewalDecisionInput.ForCorrection)
        + nameof(IpRenewalDecisionWriter.RecordDecisionChangeAsync) + nameof(IpRenewalDecisionInput.ForDecisionChange)
        + nameof(IpRenewalDecisionWriter.RecordOutcomeOfUntrustedStatementAsync) + nameof(IpRenewalDecisionInput.ForUntrustedStatement)
        + nameof(IpRenewalDecisionWriter.RecordClosureDecisionAsync) + nameof(IpRenewalDecisionWriter.RecordOutcomeAsync)
        + nameof(IpRenewalDecisionWriter.ReadPeriodStandingAsync) + nameof(IpRenewalDecisionRules.IsSettled)
        + nameof(IpRenewalDecisionWriter.RecordStandingDecisionAsync) + nameof(IpRenewalDecisionInput.ForStanding)
        + nameof(Sprk.Bff.Api.Services.Signals.DecisionRecordWriter.WriteIpRenewalDecisionAsync)
        + nameof(IpRenewalDecisionInput.ForClosure) + nameof(IpRenewalDecisionInput.ForOutcome);
}

/// <summary>CONTROL: a payload lookalike for the internal-path control. Never called.</summary>
internal sealed class IpRenewalDecisionInputLookalike;

/// <summary>CONTROL for W5's internal-path pin: the real shape must not fire; <see cref="Bypass"/> and <see cref="DirectWrite"/> must. Never called.</summary>
internal sealed class IpRenewalDecisionWriterLookalike(Spaarke.Dataverse.IGenericEntityService entities)
{
    internal Task<int> RecordClosureDecisionAsync(IpRenewalDecisionInputLookalike input, CancellationToken ct) => WriteAsync(input, null, ct);

    internal Task<int> RecordOutcomeAsync(IpRenewalDecisionInputLookalike input, CancellationToken ct) => WriteAsync(input, null, ct);

    internal Task<int> RecordStandingDecisionAsync(IpRenewalDecisionInputLookalike input, CancellationToken ct) => WriteAsync(input, null, ct);

    internal Task<int> RecordPersonCloseAsync(IpRenewalDecisionInputLookalike input, Func<CancellationToken, Task<bool>> mayWrite, CancellationToken ct) =>
        WriteAsync(input, mayWrite, ct);

    internal Task<int> RecordCorrectedOutcomeAsync(IpRenewalDecisionInputLookalike input, Func<CancellationToken, Task<bool>> mayWrite, CancellationToken ct) =>
        WriteAsync(input, mayWrite, ct);

    internal Task<int> RecordOutcomeOfUntrustedStatementAsync(IpRenewalDecisionInputLookalike input, Func<CancellationToken, Task<bool>> mayWrite, CancellationToken ct) =>
        WriteAsync(input, mayWrite, ct);

    internal Task<int> RecordDecisionChangeAsync(IpRenewalDecisionInputLookalike input, Func<CancellationToken, Task<bool>> mayChange, CancellationToken ct) =>
        WriteAsync(input, mayChange, ct);

    // A new member reaching the internal path: no entry check, no lease.
    internal Task<int> Bypass(IpRenewalDecisionInputLookalike input) => WriteUnderLeaseAsync(input, null, Guid.Empty, "t", CancellationToken.None);

    internal Task DirectWrite(CancellationToken ct) => entities.ExecuteTransactionAsync([], ct);

    private Task<int> WriteAsync(IpRenewalDecisionInputLookalike input, Func<CancellationToken, Task<bool>>? mayWrite, CancellationToken ct) =>
        WriteUnderLeaseAsync(input, mayWrite, Guid.NewGuid(), "t", ct);

    private async Task<int> WriteUnderLeaseAsync(
        IpRenewalDecisionInputLookalike input, Func<CancellationToken, Task<bool>>? mayWrite, Guid right, string token, CancellationToken ct)
    {
        if (mayWrite is not null && !await mayWrite(ct).ConfigureAwait(false))
            return 0;
        await entities.ExecuteTransactionAsync([.. WillLapseStageMove(right)], ct).ConfigureAwait(false);
        return input is null || token.Length == 0 ? 0 : 1;
    }

    private static IReadOnlyList<Microsoft.Xrm.Sdk.OrganizationRequest> WillLapseStageMove(Guid right) => right == Guid.Empty ? [] : [];
}
