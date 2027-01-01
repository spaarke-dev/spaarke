using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand: who may call what records and reads a person's close of a renewal period, from the compiled IL of
/// <c>Sprk.Bff.Api</c>. A list is EMPTY until a caller that checks the person's access adds itself here:
/// <list type="bullet">
/// <item><b>The close's record</b> (<c>DecisionRecordWriter.WriteIpPeriodCloseAsync</c>): <c>IpRenewalByHand.CloseAsync</c>, which has checked the caller's Read
/// and Write on the right, the availability and the row.</item>
/// <item><b>The correction's records</b> (<c>DecisionRecordWriter.WriteIpPeriodCorrectionAsync</c>): <c>IpRenewalByHand.StateMistakeAsync</c> for the statement of a mistake,
/// <c>IpRenewalByHand.TrueOutcomeAsync</c> for the true outcome; the same checks came first.</item>
/// <item><b>The record of a changed decision</b> (<c>DecisionRecordWriter.WriteIpPeriodDecisionChangeAsync</c>): only <c>IpModule.AddIpModule</c>'s W5 factory,
/// which hands it to W5 as a delegate; W5 has it written under the lease, reads it back and checks it.</item>
/// <item><b>The statements in force</b> (<c>IpClosedByMistakeReader.ReadInForceAsync</c>, <c>ReadAsync</c>): read as the application, so a caller has decided
/// who may ask. W5 reads them under the right's lease, for the true outcome and a changed decision; <c>IpRenewalByHand.StatementsAsync</c> after the caller's access was checked, and
/// <c>IpStageChange.LapsedPeriodAsync</c>, for a reinstatement and its preview, after the caller's Write on the right was. The rules engine asks in one place,
/// <c>RenewalMistakeStatements.ReadAsync</c>, for its own decisions about a period's Tasks and Actions; its callers are pinned in
/// <c>IpRenewalCorrectionIntakeCallerGuardTests</c>. The administrators' list (<c>IpUnfinishedList.MistakesAsync</c>) reads them behind the administrator role and
/// answers with the rights the caller can read; it alone asks which rights have such records (<c>RightsWithRecordsAsync</c>).</item>
/// <item><b>The raises to the rules engine</b> (<c>IIpRulesEngineGateway</c>'s <c>RaisePeriodCompletedAsync</c>, <c>RaisePeriodNotPayableAsync</c> and
/// <c>RaiseClosedByMistakeAsync</c>): one caller each, <c>IpPeriodCloseRaise</c>, through the interface only. Its step after a close is called by
/// the method that has just written the row (<c>IpRenewalByHand.CloseRecordedAsync</c>), as is the step after a true outcome
/// (<c>IpRenewalByHand.TrueOutcomeRecordedAsync</c>); the step after a statement by the method that has just recorded it (<c>StateMistakeAsync</c>).</item>
/// </list>
/// Enforced by: this guard, with must-fire controls (a call, a method group, a lambda) and must-not-fire controls (an allowed caller, a name only, the real
/// assembly). Not covered: reflection and <c>dynamic</c> (code review).
/// </summary>
public class IpPeriodCloseCallerGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    private const string RecordWriter = "Sprk.Bff.Api.Services.Signals.DecisionRecordWriter";
    private const string Identities = "Spaarke.Rules.Data.ApplicationRecordIdentities";
    private const string Renewals = "Sprk.Bff.Api.Services.Ip.Renewals.";
    private const string Fixtures = "Spaarke.ArchTests.IpPeriodCloseGuardControlFixtures";

    private const string Reader = "Sprk.Bff.Api.Services.Ip.IpClosedByMistakeReader";
    private const string RightIds = "System.Collections.Generic.IReadOnlyCollection`1<System.Guid>";

    private static readonly string[] PinNames =
    [
        "close record", "correction record", "decision change record", "statements in force", "statements and clashes", "rights with statements", "completed raise", "not payable raise", "mistake raise",
        "raise after a close", "raise after a statement", "raise after a true outcome",
    ];

    /// <summary>The pins no method may call yet. The change that adds the caller takes its pin off this list.</summary>
    private static readonly string[] EmptyPins = [];

    private const string ByHand = "Sprk.Bff.Api.Services.Ip.IpRenewalByHand";

    /// <summary>The administrators' list: a read behind the administrator role; the answer has only the rights the caller can read.</summary>
    private static readonly MemberSig AdministratorsList = Sig("Sprk.Bff.Api.Services.Ip.IpUnfinishedList", "MistakesAsync", Reader,
        "Sprk.Bff.Api.Services.Ip.IpUnfinishedList/Findings", Ct);

    /// <summary>The close of a period for a person: it records the close.</summary>
    internal static readonly MemberSig CloseRoute = Sig(ByHand, "CloseAsync", "System.Guid", "System.Text.Json.JsonElement", "System.String", "System.String", Ct);

    /// <summary>The step of it that has the row written, and then raises the close.</summary>
    internal static readonly MemberSig CloseRecorded = Sig(ByHand, "CloseRecordedAsync", Renewals + "IpPeriodCloseFacts", ByHand + "/CloseRequest", "System.Boolean");

    /// <summary>The statement that a period was closed by mistake: it records it, and then raises it.</summary>
    internal static readonly MemberSig MistakeRoute = Sig(ByHand, "StateMistakeAsync", "System.Guid", "System.Text.Json.JsonElement", "System.String", "System.String", Ct);

    /// <summary>The true outcome of such a period, for a person and for an administrator: it records it.</summary>
    internal static readonly MemberSig TrueOutcomeStep =
        Sig(ByHand, "TrueOutcomeAsync", ByHand + "/Caller", ByHand + "/TrueOutcomeRequest", "System.Boolean", Ct);

    /// <summary>The step of it that has the row written, and then raises the true outcome.</summary>
    internal static readonly MemberSig TrueOutcomeRecorded = Sig(ByHand, "TrueOutcomeRecordedAsync", ByHand + "/Caller", ByHand + "/TrueOutcomeRequest",
        Renewals + "IpTrueOutcomeFacts", Renewals + "IpRenewalLook", "System.Boolean");

    private const string Raise = "Sprk.Bff.Api.Services.Ip.Engine.IpPeriodCloseRaise";
    private const string ResolveGateway = "System.Func`1<" + IpCreatingActionWriterGuardTests.Gateway + ">";
    private const string Logger = "Microsoft.Extensions.Logging.ILogger";
    private const string ClosedPayload = "Sprk.Bff.Api.Services.Ip.Engine.IpPeriodClosedRaise";
    private const string MistakePayload = "Sprk.Bff.Api.Services.Ip.Engine.IpClosedByMistakeRaise";

    private static readonly MemberSig AfterClose = Sig(Raise, "AfterCloseAsync", ResolveGateway, Renewals + "IpPeriodCloseFacts", "System.DateTimeOffset", Logger);

    private static readonly MemberSig AfterStatement = Sig(Raise, "AfterStatementAsync", ResolveGateway, Renewals + "IpMistakeStatementFacts", "System.DateOnly",
        "System.DateOnly", "System.DateTimeOffset", "System.Guid", Logger);

    private static readonly MemberSig AfterTrueOutcome = Sig(Raise, "AfterTrueOutcomeAsync", ResolveGateway, Renewals + "IpTrueOutcomeFacts", "System.DateOnly",
        "System.DateOnly", "System.DateTimeOffset", Logger);

    /// <summary>The one method of <c>IpPeriodCloseRaise</c> that raises a statement and a true outcome.</summary>
    private static readonly MemberSig RaiseMistake = Sig(Raise, "RaiseMistakeAsync", ResolveGateway, MistakePayload, "System.Guid", Logger);

    private static MemberSig GatewayRaise(string type, string pin) => pin switch
    {
        "completed raise" => Sig(type, "RaisePeriodCompletedAsync", ClosedPayload, "System.Guid", Ct),
        "not payable raise" => Sig(type, "RaisePeriodNotPayableAsync", ClosedPayload, "System.Guid", Ct),
        _ => Sig(type, "RaiseClosedByMistakeAsync", MistakePayload, "System.Guid", Ct),
    };

    private static (MemberSig Target, IReadOnlySet<MemberSig> Allowed) PinOf(string pin) => pin switch
    {
        "close record" => (Sig(RecordWriter, "WriteIpPeriodCloseAsync", Renewals + "IpPeriodCloseFacts", "System.String", Identities, Ct), new HashSet<MemberSig> { CloseRoute }),
        "correction record" => (Sig(RecordWriter, "WriteIpPeriodCorrectionAsync", Renewals + "IpPeriodCorrection", Identities, Ct), new HashSet<MemberSig> { MistakeRoute, TrueOutcomeStep }),
        "decision change record" => (Sig(RecordWriter, "WriteIpPeriodDecisionChangeAsync", Renewals + "IpDecisionChangeFacts", "System.String", Identities, Ct), IpRenewalDecisionWriterCallerGuardTests.AllowedStandingRecordCallers),
        "statements in force" => (Sig(Reader, "ReadInForceAsync", RightIds, Ct), new HashSet<MemberSig>
        {
            Sig("Sprk.Bff.Api.Services.Ip.IpStageChange", "LapsedPeriodAsync", "System.Guid", "System.DateOnly", "Spaarke.Dataverse.IGenericEntityService", Reader,
                Logger, "System.String", Ct),
        }),
        // The reader's own short form, W5's judgement of a true outcome and of a changed decision, the routes' one read of a right's statements, and the rules engine's one read (task 405ad).
        "statements and clashes" => (Sig(Reader, "ReadAsync", RightIds, Ct), new HashSet<MemberSig>
        {
            Sig(Reader, "ReadInForceAsync", RightIds, Ct),
            Sig(IpRenewalDecisionWriterCallerGuardTests.Writer, "JudgeByHandAsync", IpRenewalDecisionWriterCallerGuardTests.Input, Renewals + "IpRenewalDecisionRow",
                "System.Int32", Renewals + "IpRenewalRightStatus", "System.Guid", "System.Guid", Ct),
            Sig(IpRenewalDecisionWriterCallerGuardTests.Writer, "ChangeGroundOfRowAsync", Renewals + "IpRenewalDecisionRow", "System.Int32", "System.Guid",
                "System.Guid", Ct),
            Sig(ByHand, "StatementsAsync", ByHand + "/Caller", Ct),
            Sig("Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.RenewalMistakeStatements", "ReadAsync", "System.Guid", Ct),
            Sig("Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.CorrectedCompletionActions", "StatementsOf", Reader),
            AdministratorsList,
        }),
        "rights with statements" => (Sig(Reader, "RightsWithRecordsAsync", "System.Int32", Ct), new HashSet<MemberSig> { AdministratorsList }),
        "completed raise" or "not payable raise" => (GatewayRaise(IpCreatingActionWriterGuardTests.Gateway, pin), new HashSet<MemberSig> { AfterClose }),
        "mistake raise" => (GatewayRaise(IpCreatingActionWriterGuardTests.Gateway, pin), new HashSet<MemberSig> { RaiseMistake }),
        "raise after a close" => (AfterClose, new HashSet<MemberSig> { CloseRecorded }),
        "raise after a statement" => (AfterStatement, new HashSet<MemberSig> { MistakeRoute }),
        "raise after a true outcome" => (AfterTrueOutcome, new HashSet<MemberSig> { TrueOutcomeRecorded }),
        _ => throw new ArgumentOutOfRangeException(nameof(pin)),
    };

    [Fact(DisplayName = "Close a period by hand: no BFF method calls a period raise through a gateway's own type")]
    public void ARaiseThroughAConcreteGateway_HasNoCaller()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        using var controls = ModuleDefinition.ReadModule(typeof(IpPeriodCloseGuardControlFixtures).Assembly.Location);
        var problems = new List<string>();
        foreach (var pin in new[] { "completed raise", "not payable raise", "mistake raise" })
        {
            foreach (var type in new[] { IpCreatingActionWriterGuardTests.EngineGateway, IpCreatingActionWriterGuardTests.NoEngine })
            {
                problems.AddRange(DeclarationProblems(module, GatewayRaise(type, pin), "pinned target"));
                problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), GatewayRaise(type, pin), new HashSet<MemberSig>()));
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n  ", problems));
        // Must fire.
        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
                References(controls).Where(r => r.Outer == Fixtures).ToList(), GatewayRaise(IpCreatingActionWriterGuardTests.EngineGateway, "completed raise"), new HashSet<MemberSig>()),
            p => p.StartsWith($"{Fixtures}::{nameof(IpPeriodCloseGuardControlFixtures.CompletedThroughTheEngineGateway)}(", StringComparison.Ordinal));
    }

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

    [Theory(DisplayName = "Close a period by hand: no BFF method calls a pinned entry outside its allow-list")]
    [MemberData(nameof(Pins))]
    public void EachPinIsCalledOnlyByItsAllowList(string pin)
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        var (target, allowed) = PinOf(pin);

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), target, allowed, callers: module);
        problems.AddRange(DeclarationProblems(module, target, "pinned target"));

        Assert.True(problems.Count == 0, $"The {pin} is called only by the callers listed here:\n  " + string.Join("\n  ", problems));
        Assert.Equal(EmptyPins.Contains(pin), allowed.Count == 0);
    }

    [Theory(DisplayName = "Close a period by hand, guard control (must fire): each pin called outside its allow-list")]
    [InlineData("close record", nameof(IpPeriodCloseGuardControlFixtures.CloseCall))]
    [InlineData("close record", nameof(IpPeriodCloseGuardControlFixtures.CloseMethodGroup))]
    [InlineData("correction record", nameof(IpPeriodCloseGuardControlFixtures.CorrectionCall))]
    [InlineData("correction record", nameof(IpPeriodCloseGuardControlFixtures.CorrectionLambda))]
    [InlineData("decision change record", nameof(IpPeriodCloseGuardControlFixtures.DecisionChangeCall))]
    [InlineData("decision change record", nameof(IpPeriodCloseGuardControlFixtures.DecisionChangeMethodGroup))]
    [InlineData("statements in force", nameof(IpPeriodCloseGuardControlFixtures.InForceCall))]
    [InlineData("statements in force", nameof(IpPeriodCloseGuardControlFixtures.InForceMethodGroup))]
    [InlineData("statements and clashes", nameof(IpPeriodCloseGuardControlFixtures.StatementsLambda))]
    [InlineData("rights with statements", nameof(IpPeriodCloseGuardControlFixtures.RightsCall))]
    [InlineData("completed raise", nameof(IpPeriodCloseGuardControlFixtures.CompletedCall))]
    [InlineData("not payable raise", nameof(IpPeriodCloseGuardControlFixtures.NotPayableMethodGroup))]
    [InlineData("mistake raise", nameof(IpPeriodCloseGuardControlFixtures.MistakeLambda))]
    [InlineData("raise after a close", nameof(IpPeriodCloseGuardControlFixtures.AfterCloseCall))]
    [InlineData("raise after a statement", nameof(IpPeriodCloseGuardControlFixtures.AfterStatementAwait))]
    [InlineData("raise after a true outcome", nameof(IpPeriodCloseGuardControlFixtures.AfterTrueOutcomeLambda))]
    public void FiresOutsideTheAllowList(string pin, string fixture)
    {
        using var module = ModuleDefinition.ReadModule(typeof(IpPeriodCloseGuardControlFixtures).Assembly.Location);
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var (target, allowed) = PinOf(pin);

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, allowed),
            p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Close a period by hand, guard control (must not fire): an allowed caller, and a method that only names the entries")]
    public void AnAllowedCallerPasses_AndANameOnlyDoesNotFire()
    {
        using var module = ModuleDefinition.ReadModule(typeof(IpPeriodCloseGuardControlFixtures).Assembly.Location);
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var caller = Sig(Fixtures, nameof(IpPeriodCloseGuardControlFixtures.CloseCall), RecordWriter, Renewals + "IpPeriodCloseFacts", Identities);

        Assert.DoesNotContain(
            IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, PinOf("close record").Target, new HashSet<MemberSig> { caller }, callers: module),
            p => p.StartsWith($"{Fixtures}::{nameof(IpPeriodCloseGuardControlFixtures.CloseCall)}(", StringComparison.Ordinal));
        foreach (var pin in PinNames)
        {
            var (target, allowed) = PinOf(pin);
            Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, allowed),
                p => p.StartsWith($"{Fixtures}::{nameof(IpPeriodCloseGuardControlFixtures.NameOnly)}(", StringComparison.Ordinal));
        }
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpPeriodCloseCallerGuardTests"/>: never called (they live in the test assembly).</summary>
internal static class IpPeriodCloseGuardControlFixtures
{
    internal static Task<DecisionRecordWriteResult> CloseCall(DecisionRecordWriter records, IpPeriodCloseFacts facts, ApplicationRecordIdentities identities) =>
        records.WriteIpPeriodCloseAsync(facts, "why", identities, CancellationToken.None);

    internal static Func<IpPeriodCloseFacts, string, ApplicationRecordIdentities, CancellationToken, Task<DecisionRecordWriteResult>> CloseMethodGroup(
        DecisionRecordWriter records) => records.WriteIpPeriodCloseAsync;

    internal static Task<DecisionRecordWriteResult> CorrectionCall(
        DecisionRecordWriter records, IpPeriodCorrection correction, ApplicationRecordIdentities identities) =>
        records.WriteIpPeriodCorrectionAsync(correction, identities, CancellationToken.None);

    internal static Func<IpPeriodCorrection, Task> CorrectionLambda(DecisionRecordWriter records, ApplicationRecordIdentities identities) =>
        correction => records.WriteIpPeriodCorrectionAsync(correction, identities, CancellationToken.None);

    internal static Task<DecisionRecordWriteResult> DecisionChangeCall(DecisionRecordWriter records, IpDecisionChangeFacts facts, ApplicationRecordIdentities identities) =>
        records.WriteIpPeriodDecisionChangeAsync(facts, null, identities, CancellationToken.None);

    internal static Func<IpDecisionChangeFacts, string?, ApplicationRecordIdentities, CancellationToken, Task<DecisionRecordWriteResult>> DecisionChangeMethodGroup(
        DecisionRecordWriter records) => records.WriteIpPeriodDecisionChangeAsync;

    internal static Task<IReadOnlyList<IpClosedByMistake>> InForceCall(IpClosedByMistakeReader reader) => reader.ReadInForceAsync([], CancellationToken.None);

    internal static Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyList<IpClosedByMistake>>> InForceMethodGroup(IpClosedByMistakeReader reader) =>
        reader.ReadInForceAsync;

    internal static Func<Task<IpMistakeStatements>> StatementsLambda(IpClosedByMistakeReader reader) => () => reader.ReadAsync([], CancellationToken.None);

    internal static Task<IpRightsWithMistakes> RightsCall(IpClosedByMistakeReader reader) => reader.RightsWithRecordsAsync(1, CancellationToken.None);

    internal static Task<IpRaiseOutcome> CompletedCall(IIpRulesEngineGateway gateway, IpPeriodClosedRaise raise) =>
        gateway.RaisePeriodCompletedAsync(raise, Guid.Empty, CancellationToken.None);

    internal static Task<IpRaiseOutcome> CompletedThroughTheEngineGateway(RulesEngineIpGateway gateway, IpPeriodClosedRaise raise) =>
        gateway.RaisePeriodCompletedAsync(raise, Guid.Empty, CancellationToken.None);

    internal static Func<IpPeriodClosedRaise, Guid, CancellationToken, Task<IpRaiseOutcome>> NotPayableMethodGroup(IIpRulesEngineGateway gateway) =>
        gateway.RaisePeriodNotPayableAsync;

    internal static Func<Task<IpRaiseOutcome>> MistakeLambda(IIpRulesEngineGateway gateway, IpClosedByMistakeRaise raise) =>
        () => gateway.RaiseClosedByMistakeAsync(raise, Guid.Empty, CancellationToken.None);

    internal static Task<IpRaiseOutcome> AfterCloseCall(IpPeriodCloseFacts facts, Microsoft.Extensions.Logging.ILogger logger) =>
        IpPeriodCloseRaise.AfterCloseAsync(null, facts, default, logger);

    internal static async Task<string> AfterStatementAwait(IpMistakeStatementFacts facts, Microsoft.Extensions.Logging.ILogger logger) =>
        (await IpPeriodCloseRaise.AfterStatementAsync(null, facts, default, default, default, Guid.Empty, logger)).Code;

    internal static Func<Task<IpRaiseOutcome>> AfterTrueOutcomeLambda(IpTrueOutcomeFacts facts, Microsoft.Extensions.Logging.ILogger logger) =>
        () => IpPeriodCloseRaise.AfterTrueOutcomeAsync(null, facts, default, default, default, logger);

    internal static string NameOnly() =>
        nameof(IIpRulesEngineGateway.RaisePeriodCompletedAsync) + nameof(IIpRulesEngineGateway.RaisePeriodNotPayableAsync)
        + nameof(IIpRulesEngineGateway.RaiseClosedByMistakeAsync) + nameof(IpPeriodCloseRaise.AfterCloseAsync)
        + nameof(IpPeriodCloseRaise.AfterStatementAsync) + nameof(IpPeriodCloseRaise.AfterTrueOutcomeAsync) +
        nameof(DecisionRecordWriter.WriteIpPeriodCloseAsync) + nameof(DecisionRecordWriter.WriteIpPeriodCorrectionAsync)
        + nameof(DecisionRecordWriter.WriteIpPeriodDecisionChangeAsync)
        + nameof(IpClosedByMistakeReader.ReadInForceAsync) + nameof(IpClosedByMistakeReader.ReadAsync)
        + nameof(IpClosedByMistakeReader.RightsWithRecordsAsync);
}
