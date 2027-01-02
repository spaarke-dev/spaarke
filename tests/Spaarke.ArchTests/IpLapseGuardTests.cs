using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Mono.Cecil;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 (fact contract 1.15.0): the lapse of a right by a renewal period that was not paid is read in this build, and nothing makes one. Nobody asks IP's
/// gateway for a period's last payable day (<see cref="IIpRulesEngineGateway.LastPayableDateAsync"/>), nobody asks for the check of a lapse record
/// (<see cref="IpLapseRecord.CheckAsync"/>), only the entry that refuses the record's action code asks the catalog for it, only the catalog and that check have the record's action code, and nothing but a comparison has the outcome Not paid.
/// </summary>
/// <remarks>
/// <para><b>The lists are empty</b>, except for the entry that refuses the code. A caller is added here, by full signature, in the change that makes the call, under uac-r2's review.</para>
/// <para><b>Enforced by this test</b> (compiled IL of <c>Sprk.Bff.Api</c>; for the outcome the server's sources), with must-fire controls (a call, a call in a lambda, a method
/// group, the code in a method and in a lambda, the outcome in a write) and must-not-fire controls (the name alone, a comparison, a condition of a query).</para>
/// <para><b>Not covered:</b> reflection, and the outcome's number without its name. The engine's sources are <see cref="RenewalOutcomeReadersGuardTests"/>'s.</para>
/// </remarks>
public sealed class IpLapseGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    private const string EngineFolder = "Sprk.Bff.Api.Services.Ip.Engine.";
    private const string Catalog = "Sprk.Bff.Api.Services.Signals.Actions.DecisionActionCatalog";
    private const string RecordCheck = "Sprk.Bff.Api.Services.Ip.Renewals.IpLapseRecord";

    /// <summary>The question on the interface and on both gateways.</summary>
    private static readonly IReadOnlyList<MemberSig> DateQuestions =
    [
        .. new[] { "IIpRulesEngineGateway", "NoEngineGateway", "RulesEngineIpGateway" }
            .Select(type => Sig(EngineFolder + type, "LastPayableDateAsync", "System.Guid", "System.Guid", "System.Int32", Ct)),
    ];

    private static readonly MemberSig Check = Sig(RecordCheck, "CheckAsync",
        "Microsoft.Xrm.Sdk.Entity", "System.Guid", "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRow", "Spaarke.Rules.Data.ApplicationRecordIdentities", Ct);

    /// <summary>The methods that may ask for the last payable day.</summary>
    private static readonly IReadOnlySet<MemberSig> DateCallers = new HashSet<MemberSig>();

    /// <summary>The methods that may ask for the check of a lapse record.</summary>
    private static readonly IReadOnlySet<MemberSig> CheckCallers = new HashSet<MemberSig>();

    /// <summary>The two ways to get the lapse's definition from the catalog.</summary>
    private static readonly MemberSig CatalogList = Sig(Catalog, "get_IpLapseActions");

    private static readonly MemberSig CatalogLookup = Sig(Catalog, "TryGetIpLapse", "System.String", "Sprk.Bff.Api.Services.Signals.Actions.DecisionActionDefinition&");

    /// <summary>The one method that looks the code up: it refuses a code that a person or a tool gives.</summary>
    private static readonly IReadOnlySet<MemberSig> LookupCallers = new HashSet<MemberSig>
    {
        Sig("Sprk.Bff.Api.Services.Signals.DecisionRecordWriter", "ValidateGate", "Sprk.Bff.Api.Services.Signals.GateDecisionRecordRequest"),
    };

    private static IEnumerable<(MemberSig Target, IReadOnlySet<MemberSig> Callers)> Pinned => DateQuestions.Select(q => (q, DateCallers))
        .Append((Check, CheckCallers)).Append((CatalogList, new HashSet<MemberSig>())).Append((CatalogLookup, LookupCallers));

    [Fact(DisplayName = "Lapse: nobody asks the gateway for a period's last payable day, nobody asks for the check of a lapse record, and only the refusing entry looks its code up")]
    public void NobodyAsks()
    {
        using var module = ModuleDefinition.ReadModule(typeof(IIpRulesEngineGateway).Assembly.Location);
        var references = References(module);

        var problems = Pinned.SelectMany(p => IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, p.Target, p.Callers, module)
            .Concat(DeclarationProblems(module, p.Target, "pinned target"))).ToList();

        Assert.True(problems.Count == 0, "These have a closed list of callers:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "Lapse: a caller that is not listed fires, as a call, in a lambda and as a method group; the name alone does not (controls)")]
    public void AnotherCaller_Fires()
    {
        using var module = ModuleDefinition.ReadModule(typeof(IpLapseControl).Assembly.Location);
        var references = References(module).Where(r => r.Outer == typeof(IpLapseControl).FullName).ToList();

        var problems = string.Join("\n", Pinned.SelectMany(p => IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, p.Target, p.Callers)));

        foreach (var name in new[]
                 {
                     nameof(IpLapseControl.AsksTheGateway), nameof(IpLapseControl.AsksInALambda), nameof(IpLapseControl.AsksAsAMethodGroup),
                     nameof(IpLapseControl.AsksOneGateway), nameof(IpLapseControl.ChecksARecord),
                     nameof(IpLapseControl.TakesTheDefinition), nameof(IpLapseControl.LooksTheCodeUp),
                 })
        {
            Assert.Contains(name, problems);
        }

        Assert.DoesNotContain(nameof(IpLapseControl.NameOnly), problems);
    }

    /// <summary>"Method loads the code" of every load outside the catalog and the record's check.</summary>
    private static List<string> CodeProblems(IEnumerable<IlCallScan.FileLoad> loads) =>
        [.. loads.Where(l => l.OpCode == "ldstr" && l.Value.Contains(DecisionActionCatalog.IpRenewalLapsedCode, StringComparison.OrdinalIgnoreCase))
            .Where(l => OuterType(l.Method) is not (Catalog or RecordCheck)).Select(l => l.Method + " loads " + l.Value).Distinct()];

    private static string OuterType(string method) => method[..method.IndexOf("::", StringComparison.Ordinal)].Split('+')[0];

    [Fact(DisplayName = "Lapse: only the catalog and the check of a lapse record have its action code, so nothing writes one; controls fire")]
    public void OnlyTheCatalogAndTheCheckHaveTheCode()
    {
        Assert.Equal("ip-renewal-lapsed", DecisionActionCatalog.IpRenewalLapsedCode);
        var loads = IlCallScan.FileLoads(typeof(Program).Assembly.Location);

        Assert.Empty(CodeProblems(loads));
        Assert.Contains(loads, l => OuterType(l.Method) == RecordCheck && l.Value == DecisionActionCatalog.IpRenewalLapsedCode); // the scan sees the code where it is read
        Assert.Empty(CodeProblems(IlCallScan.FileLoads(RulesDataLibrary.Assembly.Location)));

        var controls = CodeProblems(IlCallScan.FileLoads(typeof(IpLapseControl).Assembly.Location).Where(l => OuterType(l.Method) == typeof(IpLapseControl).FullName));
        Assert.Contains(controls, p => p.Contains(nameof(IpLapseControl.NamesTheCode), StringComparison.Ordinal));
        Assert.Contains(controls, p => p.Contains("+<>c::", StringComparison.Ordinal));
        Assert.Equal(2, controls.Count);
    }

    // ── The outcome ──

    private static readonly string[] EngineSources = ["src/server/api/Sprk.Bff.Api/Services/Rules/", "src/server/shared/Spaarke.Rules/"];

    /// <summary>What reads the outcome: a comparison, a pattern, the arm of a switch, a condition of a query. And its two declarations, with the arm that gives its code.</summary>
    private static readonly Regex Reads = new(
        @"(==|!=|\bis|\bor|\bnot)\s*(IpFactCodes\.)?OutcomeNotPaid\b"
        + @"|\bIpFactCodes\.OutcomeNotPaid\s*=>\s*OutcomeNotPaid\b"
        + @"|\b(IpFactCodes\.)?OutcomeNotPaid\s*(?=\bor\b)"
        + @"|\bAddCondition\([^;]*ConditionOperator\.(Equal|NotEqual),\s*\(int\)IpFactCodes\.OutcomeNotPaid\)"
        + @"|\bconst (long|string) OutcomeNotPaid\b", RegexOptions.CultureInvariant);

    private static IReadOnlyList<string> Writes(string file, string code) =>
        [.. Regex.Matches(Reads.Replace(code, m => new string(' ', m.Length)), @"\bOutcomeNotPaid\b", RegexOptions.CultureInvariant)
            .Select(m => file + ":" + SourceScan.LineOf(code, m.Index))];

    [Fact(DisplayName = "Lapse: outside the engine's sources the outcome Not paid is only compared with, never written")]
    public void NothingWritesTheOutcome()
    {
        var files = SourceScan.ServerSourceFiles().Select(f => (Path: f, Name: SourceScan.Relative(f).Replace('\\', '/')))
            .Where(f => !EngineSources.Any(folder => f.Name.StartsWith(folder, StringComparison.Ordinal)))
            .Where(f => SourceScan.ReadText(f.Path).Contains("OutcomeNotPaid", StringComparison.Ordinal)).ToList();

        var found = files.SelectMany(f => Writes(f.Name, SourceScan.CodeText(SourceScan.ReadLines(f.Path)))).ToList();

        Assert.True(found.Count == 0, "Nothing writes this outcome in this build:\n" + string.Join("\n", found));
        Assert.Contains(files, f => f.Name.EndsWith("/IpRenewalDecisionRules.cs", StringComparison.Ordinal)); // the scan sees the outcome where it is read
    }

    [Theory(DisplayName = "Lapse control: the outcome in a write fires; a comparison, a pattern, the arm of a switch and a condition of a query do not")]
    [InlineData("row[Column] = new OptionSetValue((int)IpFactCodes.OutcomeNotPaid);", true)]
    [InlineData("var outcome = IpFactCodes.OutcomeNotPaid;", true)]
    [InlineData("kind == 1 ? IpFactCodes.OutcomeNotPaid : null", true)]
    [InlineData("IpRenewalDecisionKey.Abandon => IpFactCodes.OutcomeNotPaid,", true)]
    [InlineData("IReadOnlyList<long> Outcomes = [OutcomePaid, IpFactCodes.OutcomeNotPaid];", true)]
    [InlineData("facts with { Outcome = IpRenewalDecisionKey.OutcomeNotPaid }", true)]
    [InlineData("row.Outcome == IpFactCodes.OutcomeNotPaid && x", false)]
    [InlineData("v is OutcomeAbandoned or OutcomeNotPaid;", false)]
    [InlineData("IpFactCodes.OutcomeNotPaid => OutcomeNotPaid,", false)]
    [InlineData("query.Criteria.AddCondition(OutcomeColumn, ConditionOperator.Equal, (int)IpFactCodes.OutcomeNotPaid);", false)]
    public void Control_AWrite(string code, bool fires) => Assert.Equal(fires, Writes("File.cs", code).Count > 0);
}

/// <summary>Asks for what nobody may ask for, and has the code: every method but <see cref="NameOnly"/> must be flagged. Never run.</summary>
internal static class IpLapseControl
{
    internal static Task<IpLapseDateAnswer> AsksTheGateway(IIpRulesEngineGateway gateway) => gateway.LastPayableDateAsync(Guid.Empty, Guid.Empty, 1, CancellationToken.None);

    internal static Func<Task<IpLapseDateAnswer>> AsksInALambda(IIpRulesEngineGateway gateway) =>
        () => gateway.LastPayableDateAsync(Guid.Empty, Guid.Empty, 1, CancellationToken.None);

    internal static Func<Guid, Guid, int, CancellationToken, Task<IpLapseDateAnswer>> AsksAsAMethodGroup(IIpRulesEngineGateway gateway) => gateway.LastPayableDateAsync;

    internal static Task<IpLapseDateAnswer> AsksOneGateway(RulesEngineIpGateway gateway) => gateway.LastPayableDateAsync(Guid.Empty, Guid.Empty, 1, CancellationToken.None);

    internal static Task<IpLapseRecordTrust> ChecksARecord(Entity record, IpRenewalDecisionRow row, ApplicationRecordIdentities identities) =>
        IpLapseRecord.CheckAsync(record, Guid.Empty, row, identities, CancellationToken.None);

    internal static string TakesTheDefinition() => DecisionActionCatalog.IpLapseActions[0].Code;

    internal static bool LooksTheCodeUp(string code) => DecisionActionCatalog.TryGetIpLapse(code, out _);

    internal static string NamesTheCode() => DecisionActionCatalog.IpRenewalLapsedCode;

    internal static Func<string> NamesTheCodeInALambda() => () => "ip-renewal-lapsed";

    internal static string NameOnly() => nameof(IIpRulesEngineGateway.LastPayableDateAsync) + nameof(IpLapseRecord.CheckAsync);
}
