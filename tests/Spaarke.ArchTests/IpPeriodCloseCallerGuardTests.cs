using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand: who may call what records and reads a person's close of a renewal period, from the compiled IL of
/// <c>Sprk.Bff.Api</c>. The lists of the records are EMPTY until a caller that checks the person's access adds itself here:
/// <list type="bullet">
/// <item><b>The close's record</b> (<c>DecisionRecordWriter.WriteIpPeriodCloseAsync</c>).</item>
/// <item><b>The correction's records</b> (<c>DecisionRecordWriter.WriteIpPeriodCorrectionAsync</c>): the statement of a mistake, and the true outcome.</item>
/// <item><b>The statements in force</b> (<c>IpClosedByMistakeReader.ReadInForceAsync</c>, <c>ReadAsync</c>): read as the application, so a caller has decided
/// who may ask. W5 reads them under the right's lease, for the true outcome.</item>
/// </list>
/// Enforced by: this guard, with must-fire controls (a call, a method group, a lambda) and must-not-fire controls (an allowed caller, a name only, the real
/// assembly). Not covered: reflection and <c>dynamic</c> (code review).
/// </summary>
public class IpPeriodCloseCallerGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    private const string RecordWriter = "Sprk.Bff.Api.Services.Signals.DecisionRecordWriter";
    private const string Identities = "Sprk.Bff.Api.Services.Signals.ApplicationRecordIdentities";
    private const string Renewals = "Sprk.Bff.Api.Services.Ip.Renewals.";
    private const string Fixtures = "Spaarke.ArchTests.IpPeriodCloseGuardControlFixtures";

    private const string Reader = "Sprk.Bff.Api.Services.Ip.IpClosedByMistakeReader";
    private const string RightIds = "System.Collections.Generic.IReadOnlyCollection`1<System.Guid>";

    private static readonly string[] PinNames = ["close record", "correction record", "statements in force", "statements and clashes"];

    private static (MemberSig Target, IReadOnlySet<MemberSig> Allowed) PinOf(string pin) => pin switch
    {
        "close record" => (Sig(RecordWriter, "WriteIpPeriodCloseAsync", Renewals + "IpPeriodCloseFacts", "System.String", Identities, Ct), new HashSet<MemberSig>()),
        "correction record" => (Sig(RecordWriter, "WriteIpPeriodCorrectionAsync", Renewals + "IpPeriodCorrection", Identities, Ct), new HashSet<MemberSig>()),
        "statements in force" => (Sig(Reader, "ReadInForceAsync", RightIds, Ct), new HashSet<MemberSig>()),
        // The reader's own short form, and W5's judgement of a true outcome.
        "statements and clashes" => (Sig(Reader, "ReadAsync", RightIds, Ct), new HashSet<MemberSig>
        {
            Sig(Reader, "ReadInForceAsync", RightIds, Ct),
            Sig(IpRenewalDecisionWriterCallerGuardTests.Writer, "JudgeByHandAsync", IpRenewalDecisionWriterCallerGuardTests.Input, Renewals + "IpRenewalDecisionRow",
                "System.Int32", Renewals + "IpRenewalRightStatus", "System.Guid", "System.Guid", Ct),
        }),
        _ => throw new ArgumentOutOfRangeException(nameof(pin)),
    };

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
    }

    [Theory(DisplayName = "Close a period by hand, guard control (must fire): each pin called outside its allow-list")]
    [InlineData("close record", nameof(IpPeriodCloseGuardControlFixtures.CloseCall))]
    [InlineData("close record", nameof(IpPeriodCloseGuardControlFixtures.CloseMethodGroup))]
    [InlineData("correction record", nameof(IpPeriodCloseGuardControlFixtures.CorrectionCall))]
    [InlineData("correction record", nameof(IpPeriodCloseGuardControlFixtures.CorrectionLambda))]
    [InlineData("statements in force", nameof(IpPeriodCloseGuardControlFixtures.InForceCall))]
    [InlineData("statements in force", nameof(IpPeriodCloseGuardControlFixtures.InForceMethodGroup))]
    [InlineData("statements and clashes", nameof(IpPeriodCloseGuardControlFixtures.StatementsLambda))]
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

    internal static Task<IReadOnlyList<IpClosedByMistake>> InForceCall(IpClosedByMistakeReader reader) => reader.ReadInForceAsync([], CancellationToken.None);

    internal static Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyList<IpClosedByMistake>>> InForceMethodGroup(IpClosedByMistakeReader reader) =>
        reader.ReadInForceAsync;

    internal static Func<Task<IpMistakeStatements>> StatementsLambda(IpClosedByMistakeReader reader) => () => reader.ReadAsync([], CancellationToken.None);

    internal static string NameOnly() =>
        nameof(DecisionRecordWriter.WriteIpPeriodCloseAsync) + nameof(DecisionRecordWriter.WriteIpPeriodCorrectionAsync)
        + nameof(IpClosedByMistakeReader.ReadInForceAsync) + nameof(IpClosedByMistakeReader.ReadAsync);
}
