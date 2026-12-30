using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 414c: what moved to the library <c>Spaarke.Rules.Data</c> is defined there and nowhere else in <c>src/server</c>. Two
/// definitions of one judgement can differ, and then two hosts judge the same right in two ways.
/// </summary>
/// <remarks>
/// <para>Two scans of the comment-free source. (1) Every type the library declares: no other file declares a type of that name. (2) The parts the moved code
/// took along (<see cref="Parts"/>): a check, a derived id, a code or a column name. A method that only hands on to the library's is no copy.</para>
/// <para><b>Baseline</b> (<see cref="OlderCopies"/>): code that had its own form before the move, by file and part, with its count. It is a ratchet: a file not
/// listed fails, a listed file with more fails, and one with fewer lowers its count.</para>
/// <para>Enforced by: this guard (CI and the Stop hook), with a must-fire control for each part and for a type, and must-not-fire controls (a method that hands on,
/// a comment, a constant that refers to the library's). It goes by name and text.</para>
/// <para><b>Maintenance.</b> A failure means: use the library's type or part (from a project that cannot reference it, use what that project shares with it). ADR-002
/// (one owner per invariant).</para>
/// </remarks>
public sealed class RulesDataSingleDefinitionGuardTests
{
    /// <summary>A part with one definition: its name, the text a definition of it has, and the library's file that holds it.</summary>
    internal sealed record Part(string Name, string Pattern, string File)
    {
        internal Regex Form { get; } = new(Pattern, RegexOptions.CultureInvariant);
    }

    /// <summary>The end of a method that is its own: not one whose whole body hands on to the library, or to one of the two BFF names that do (which this guard reads too).</summary>
    private const string OwnBody =
        @"\s*\([^()]*\)(?!\s*=>\s*(?:\w+\.)*(?:DataverseRecordFault|RecordContainerResolver|ApplicationUserRow|ApplicationUserCheck|DecisionRecordRow|IpRenewalPeriodIds|IpOwnership)\.\w+\s*\()";

    private const string NotFound = "the not-found check";
    private const string NotFoundCode = "the not-found fault code";
    private const string ApplicationUserPart = "the application-user check";
    private const string PeriodsCovered = "the periods-covered column";

    internal static readonly IReadOnlyList<Part> Parts =
    [
        new(NotFound, @"\bbool\s+Is(?:Record)?NotFound(?:InChain)?(?!\s*\(\s*ODataError\b)" + OwnBody, "DataverseRecordFault.cs"),
        new(NotFoundCode, @"(?i:0x80040217)|-\s*2147220969\b", "DataverseRecordFault.cs"),
        new(ApplicationUserPart, @"\bbool\s+IsApplicationUser(?:Row)?" + OwnBody, "ApplicationUserRow.cs"),
        new("the Decision Record's derived id", @"\bGuid\s+DecisionRecordIdOf" + OwnBody + @"|""decision-record-id:", "DecisionRecordRow.cs"),
        new("the reinstatement code and its key", @"""ip-reinstate(?:-|"")", "DecisionRecordRow.cs"),
        new("the row ids of a right's periods", @">\s+PeriodsById" + OwnBody, "IpRenewalRowColumns.cs"),
        new("the current owners", @"\bCurrentOwners\s*\(\s*(?:IReadOnly|IEnumerable|List|this\b)|\brecord\s+(?:class\s+|struct\s+)?(?:OwnershipRow|Effective\s*<)", "IpOwnership.cs"),
        new(PeriodsCovered, @"""sprk_periodscovered""", "IpRenewalRowColumns.cs"),
        new("the closed reason of a lapsed right", @"""LAPSED""", "IpRenewalRowColumns.cs"),
        new("the renewal and reinstatement codes",
            @"""(?:ip_renewal\.(?:history_unreadable|reinstatement_unavailable|person_rows_with_application)|ip_reinstate_re(?:ad|cord)\.\w+|application_decision_record\.\w+)""", "*"),
    ];

    /// <summary>What had its own form before the move: file (relative to <c>src/server</c>) and part → how many.</summary>
    internal static readonly IReadOnlyDictionary<(string File, string Part), int> OlderCopies = new Dictionary<(string File, string Part), int>
    {
        [("api/Sprk.Bff.Api/Api/Finance/InvoiceSubmissionEndpoints.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Dataverse/InvoiceFamilyCoreRecordGuard.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Dataverse/RecordService.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Finance/HumanDecisionSignalClose.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Finance/Submission/EmlMarkedPartReader.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Finance/Submission/InvoiceSubmissionAfterSteps.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Finance/Submission/InvoiceSubmissionPersister.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Finance/Submission/InvoiceSubmissionService.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Finance/Submission/SourceDocumentFileRead.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Finance/Submission/SubmissionCommitGate.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Finance/Submission/SubmissionEvaluationOutcome.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Finance/SubmissionOverrideService.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Jobs/Handlers/InvoiceSubmissionProcessingJobHandler.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Signals/Billing/BillingFirmReasonReplay.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Signals/DecisionCommitService.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Signals/PersonalToDoAssignee.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Signals/SignalReevaluationJob.cs", NotFound)] = 1,
        [("shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs", NotFound)] = 1,
        [("shared/Spaarke.Dataverse/Onboarding/ImportBatchStore.cs", NotFound)] = 1,
        [("api/Sprk.Bff.Api/Services/Dataverse/GridConfigurationService.cs", NotFoundCode)] = 1,
        [("api/Sprk.Bff.Api/Services/Dataverse/RecordService.cs", NotFoundCode)] = 1,
        [("api/Sprk.Bff.Api/Services/Dataverse/SavedQueryService.cs", NotFoundCode)] = 1,
        [("api/Sprk.Bff.Api/Services/Finance/Procedures/ProcedureAssignmentService.cs", NotFoundCode)] = 1,
        [("api/Sprk.Bff.Api/Services/Onboarding/OnboardingApprovalService.cs", NotFoundCode)] = 1,
        [("api/Sprk.Bff.Api/Services/Registration/DataverseEnvironmentService.cs", NotFoundCode)] = 1,
        [("shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs", NotFoundCode)] = 2,
        [("shared/Spaarke.Dataverse/Onboarding/ImportBatchStore.cs", NotFoundCode)] = 1,
        [("api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs", ApplicationUserPart)] = 1,
        [("api/Sprk.Bff.Api/Services/Ip/IpFactSource.cs", PeriodsCovered)] = 1,
        [("api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalRules.cs", PeriodsCovered)] = 1,
    };

    private const string Server = "src/server/";

    /// <summary>The comment-free text of every server source file, by its path relative to <c>src/server</c>.</summary>
    private static readonly Lazy<IReadOnlyDictionary<string, string>> Code = new(() => SourceScan.ServerSourceFiles()
        .Select(f => (Path: SourceScan.Relative(f).Replace('\\', '/'), Text: SourceScan.CodeText(SourceScan.ReadLines(f))))
        .Where(f => f.Path.StartsWith(Server, StringComparison.Ordinal))
        .ToDictionary(f => f.Path[Server.Length..], f => f.Text, StringComparer.Ordinal));

    private static readonly string LibraryFolder = RulesDataLibrary.Folder[Server.Length..];

    /// <summary>How often each file outside the part's own holds a definition of each part.</summary>
    internal static Dictionary<(string File, string Part), int> Copies(IReadOnlyDictionary<string, string> code) =>
        Parts.SelectMany(part => code
                .Where(f => part.File == "*" ? !f.Key.StartsWith(LibraryFolder, StringComparison.Ordinal) : f.Key != LibraryFolder + part.File)
                .Select(f => (Key: (File: f.Key, Part: part.Name), Count: part.Form.Count(f.Value))))
            .Where(c => c.Count > 0)
            .ToDictionary(c => c.Key, c => c.Count);

    /// <summary>The names of the types the library declares itself (a nested or a compiler-made one is part of another).</summary>
    private static IReadOnlyList<string> LibraryTypeNames() =>
        RulesDataLibrary.Types.Where(t => !t.IsNested && t.Namespace == RulesDataLibrary.Name && !t.Name.Contains('<', StringComparison.Ordinal))
            .Select(t => t.Name.Split('`')[0]).Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>"file declares Name" for every type of <paramref name="names"/> declared outside the library.</summary>
    internal static List<string> SecondTypes(IReadOnlyDictionary<string, string> code, IReadOnlyList<string> names)
    {
        var declares = new Regex(@"\b(?:class|struct|interface|enum|record)\s+(?<name>" + string.Join("|", names.Select(Regex.Escape)) + @")\b", RegexOptions.CultureInvariant);
        return code.Where(f => !f.Key.StartsWith(LibraryFolder, StringComparison.Ordinal))
            .SelectMany(f => declares.Matches(f.Value).Select(m => $"{f.Key} declares {m.Groups["name"].Value}"))
            .Distinct().Order(StringComparer.Ordinal).ToList();
    }

    [Fact(DisplayName = "414c: every type of Spaarke.Rules.Data is declared there and nowhere else in src/server")]
    public void EveryType_IsDeclaredOnce()
    {
        var names = LibraryTypeNames();
        Assert.Contains(nameof(IpFactReadModel), names);
        Assert.Contains(nameof(WriterCreatedRecord), names);
        Assert.Contains(nameof(IpReinstateDecisionKey), names);

        var second = SecondTypes(Code.Value, names);
        Assert.True(second.Count == 0, "Use the type of Spaarke.Rules.Data:\n  " + string.Join("\n  ", second));
    }

    [Fact(DisplayName = "414c: every part that moved with Spaarke.Rules.Data has no new copy in src/server; the older copies are exactly the listed ones")]
    public void EveryPart_IsDefinedOnce()
    {
        var found = Copies(Code.Value);
        var problems = found.Where(f => f.Value > OlderCopies.GetValueOrDefault(f.Key)).Select(f => $"{f.Key.File}: {f.Key.Part} ({f.Value}, listed {OlderCopies.GetValueOrDefault(f.Key)})")
            .Concat(OlderCopies.Where(o => found.GetValueOrDefault(o.Key) < o.Value).Select(o => $"{o.Key.File}: {o.Key.Part} is down to {found.GetValueOrDefault(o.Key)}; lower its entry"))
            .Order(StringComparer.Ordinal).ToList();

        Assert.True(problems.Count == 0, "Use the definition in Spaarke.Rules.Data (or lower the baseline):\n  " + string.Join("\n  ", problems));
        // The definition itself is where the part says: a renamed one would leave the scan blind.
        Assert.All(Parts.Where(p => p.File != "*"), p => Assert.True(p.Form.IsMatch(Code.Value[LibraryFolder + p.File]), $"{p.File} no longer holds {p.Name}"));
        Assert.Contains(Code.Value, f => f.Key.StartsWith(LibraryFolder, StringComparison.Ordinal) && Parts.Single(p => p.File == "*").Form.IsMatch(f.Value));
    }

    [Theory(DisplayName = "414c control (must fire): a copy of each part in a new file")]
    [InlineData("private static bool IsRecordNotFound(Exception ex) { return Check(ex); }")]
    [InlineData("internal static bool IsRecordNotFoundInChain(Exception? ex) => ex is not null && Walk(ex);")]
    [InlineData("private static bool IsNotFound(Exception ex) => ex.Message.Length > 0;")]
    [InlineData("private const int Missing = -2147220969;")]
    [InlineData("if (code == unchecked((int)0x80040217)) return null;")]
    [InlineData("private static bool IsApplicationUser(Entity row) => row.Contains(column);")]
    [InlineData("internal static Guid DecisionRecordIdOf(Guid key) => new(Hash(key));")]
    [InlineData("var text = \"decision-record-id:\" + key;")]
    [InlineData("const string Code = \"ip-reinstate\";")]
    [InlineData("var key = $\"ip-reinstate-dr-{right}\";")]
    [InlineData("internal static IReadOnlyDictionary<Guid, int> PeriodsById(Guid rightId, Guid? item) => Build(rightId);")]
    [InlineData("internal static IReadOnlyList<Row> CurrentOwners(IReadOnlyList<Row> family, DateOnly asOf) => family;")]
    [InlineData("internal sealed record OwnershipRow(Guid Id);")]
    [InlineData("internal sealed record Effective<T>(T Row, bool Inherited);")]
    [InlineData("var covered = Int(row, \"sprk_periodscovered\");")]
    [InlineData("return code == \"LAPSED\";")]
    [InlineData("log.LogWarning(\"{Code}\", \"ip_renewal.history_unreadable\");")]
    [InlineData("const string Full = \"ip_reinstate_read.page_full\";")]
    [InlineData("const string Changed = \"ip_reinstate_record.changed\";")]
    public void ACopyOfAPart_Fires(string code) =>
        Assert.Single(Copies(new Dictionary<string, string>(StringComparer.Ordinal) { ["api/Sprk.Bff.Api/Services/NewFile.cs"] = SourceScan.CodeText([code]) }));

    [Theory(DisplayName = "414c control (must not fire): a method that hands on to the library, a use of a part, another code, a comment")]
    [InlineData("internal static bool IsRecordNotFound(Exception ex) => DataverseRecordFault.IsRecordNotFound(ex);")]
    [InlineData("internal static bool IsApplicationUser(Entity row) => Spaarke.Rules.Data.ApplicationUserRow.IsApplicationUser(row);")]
    [InlineData("internal static Guid DecisionRecordIdOf(Guid key) => DecisionRecordRow.DecisionRecordIdOf(key);")]
    [InlineData("internal static IReadOnlyDictionary<Guid, int> PeriodsById(Guid rightId, Guid? item) =>\n    IpRenewalPeriodIds.PeriodsById(rightId, item);")]
    [InlineData("private static bool IsRecordNotFound(Exception ex)\n    => Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.IsRecordNotFoundInChain(ex);")]
    [InlineData("protected static bool IsNotFound(ODataError ex) => ex.ResponseStatusCode == 404;")]
    [InlineData("catch (Exception ex) when (DataverseRecordFault.IsRecordNotFoundInChain(ex)) { }")]
    [InlineData("var owners = IpOwnership.CurrentOwners(world.FamilyOwnership, world.RightOwnership, asOf);")]
    [InlineData("internal const string LapsedClosedReasonCode = IpRenewalCodes.LapsedClosedReasonCode;")]
    [InlineData("const string Other = \"ip-reinstated\"; const string Text = \"LAPSED_LATER\"; const int Code = -2147220960;")]
    [InlineData("// a record that is gone is 0x80040217, \"LAPSED\"")]
    public void AUseOfAPart_DoesNotFire(string code) =>
        Assert.Empty(Copies(new Dictionary<string, string>(StringComparer.Ordinal) { ["api/Sprk.Bff.Api/Services/NewFile.cs"] = SourceScan.CodeText(code.Split('\n')) }));

    [Fact(DisplayName = "414c control: a second type of the same name fires in each form; a use of the type, a longer name and the library's own file do not")]
    public void ASecondType_Controls()
    {
        static List<string> Of(string path, string code) =>
            SecondTypes(new Dictionary<string, string>(StringComparer.Ordinal) { [path] = SourceScan.CodeText([code]) }, LibraryTypeNames());

        foreach (var declaration in new[]
                 {
                     "internal static class IpRenewalHistory { }", "internal static partial class IpFactReadModel { }", "internal sealed record IpFactRight(Guid Id);",
                     "internal interface IIpRenewalHistoryRow { }", "internal enum IpRenewalRowKind { Counts }", "internal abstract class IpRenewalJudgedHistory<T> { }",
                 })
            Assert.Single(Of("api/Sprk.Bff.Api/Services/NewFile.cs", declaration));

        Assert.Empty(Of("api/Sprk.Bff.Api/Services/NewFile.cs", "var h = IpRenewalHistory.Judge(rows, id, me, creators, null); class IpRenewalHistoryPage { }"));
        Assert.Empty(Of("api/Sprk.Bff.Api/Services/NewFile.cs", "// class IpRenewalHistory"));
        Assert.Empty(Of(LibraryFolder + "IpRenewalHistory.cs", "internal static class IpRenewalHistory { }"));
    }
}
