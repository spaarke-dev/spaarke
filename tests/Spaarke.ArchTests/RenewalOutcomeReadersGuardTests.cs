using System.Reflection;
using System.Text.RegularExpressions;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405ah: who reads the outcome of a renewal period, and that each reader answers for every value. A value with no place in a reader
/// would get the answer of the values it does not name, so a new value has to be given its place in each reader by hand.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><see cref="Readers"/>: each method that answers from a <see cref="RenewalPeriodOutcome"/> names every member and has no default arm. The compiler asks the
/// same of a switch expression without one (CS8509); this guard keeps the default arm out.</item>
/// <item><see cref="OfTheNumber"/>: each method that answers from the stored number names every value of <see cref="IpFactCodes"/>. A number that is none of them
/// is unknown there, so these have an arm for it.</item>
/// <item>No other server code names a member (<see cref="Elsewhere"/>): a new reader is added to the table, and to the tests of its answers.</item>
/// <item>The engine reads "Not paid" and never writes it (<see cref="Writes"/>): its number stands only in a comparison or a switch arm. That the engine writes
/// no value to the column at all is <see cref="IpRenewalW5ColumnGuardTests"/>'s.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire controls (a member left out, a default arm, a reader outside the table, the number in a
/// write) and must-not-fire controls (a comment, another list's same number, the real tree).
/// </remarks>
public sealed class RenewalOutcomeReadersGuardTests
{
    private const string Fingerprint = "src/server/shared/Spaarke.Rules/Evaluation/Cycles/RenewalInputsFingerprint.cs";
    private const string Comparison = "src/server/api/Sprk.Bff.Api/Services/Rules/Sweeps/RenewalCheck/RenewalComparison.cs";
    private const string CheckRead = "src/server/api/Sprk.Bff.Api/Services/Rules/Sweeps/RenewalCheck/RenewalCheckRead.cs";
    private const string CheckService = "src/server/api/Sprk.Bff.Api/Services/Rules/Sweeps/RenewalCheck/RenewalCheckService.cs";
    private const string RowReader = "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/IpRenewalRowReader.cs";
    private const string Intake = "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/IpRenewalCompletionIntake.cs";
    private const string InputsReader = "src/server/api/Sprk.Bff.Api/Services/Rules/Evaluation/RenewalInputsReader.cs";
    private const string RenewalCheckColumns = "src/server/api/Sprk.Bff.Api/Services/Rules/Sweeps/RenewalCheck/RenewalCheckColumns.cs";
    private const string ClosureGroup = "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/ClosureGroup.cs";

    private static readonly string[] EngineFolders = ["src/server/api/Sprk.Bff.Api/Services/Rules/", "src/server/shared/Spaarke.Rules/"];

    /// <summary>The methods that answer from a member of the enum, by file and the text their body follows.</summary>
    private static readonly IReadOnlyList<(string File, string Method)> Readers =
    [
        (Fingerprint, "WithoutOwnEffect(RenewalPeriodOutcome outcome)"),
        (Fingerprint, "IsPaid(RenewalPeriodOutcome outcome)"),
        (Fingerprint, "IsRecorded(RenewalPeriodOutcome outcome)"),
        (Fingerprint, "IsNotPayable(RenewalPeriodOutcome outcome)"),
        (Fingerprint, "IsOpen(RenewalPeriodOutcome outcome)"),
        (InputsReader, "IsCancelled(RenewalPeriodOutcome outcome)"),
        (InputsReader, "IsStandingAbandoned(RenewalPeriodOutcome outcome)"),
        (Comparison, "IsOpen(RenewalPeriodOutcome outcome)"),
        (Comparison, "IsNotPayable(RenewalPeriodOutcome outcome)"),
        (Comparison, "Against(RenewalPeriodOutcome outcome, List<RenewalTaskRow> work)"),
        (CheckRead, "EndOf(RenewalPeriodOutcome outcome)"), // task 405l: how a period ended, for the lists about ended periods; RenewalCheckReaderCompletionsTests has its answer to each
        (CheckService, "IsAbandoned(RenewalPeriodOutcome outcome)"), // task 405l: which outcomes ask for a closed record; RenewalCheckServiceTests has its answer to each
    ];

    /// <summary>The methods that answer from the stored number.</summary>
    private static readonly IReadOnlyList<(string File, string Method)> OfTheNumber =
    [
        (RowReader, "OutcomeOf(IpRenewalDecisionRow row)"),
        (Intake, "BaseDateOf(IpRenewalRowRead row)"),
    ];

    private static readonly IReadOnlyList<string> Members = Enum.GetNames<RenewalPeriodOutcome>();

    /// <summary>The names of the stored values, from IP's constants.</summary>
    private static readonly IReadOnlyList<string> Numbers = typeof(IpFactCodes).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
        .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(long) && f.Name.StartsWith("Outcome", StringComparison.Ordinal)).Select(f => f.Name).ToList();

    [Fact(DisplayName = "405ah: each reader of a renewal period's outcome names every value and has no default arm")]
    public void EachReader_NamesEveryValue()
    {
        Assert.Equal(11, Members.Count);
        Assert.Equal(7, Numbers.Count);
        var problems = Readers.SelectMany(r => ProblemsOf(r.Method, BodyOf(Code(r.File), r.Method), "RenewalPeriodOutcome", Members, mayHaveDefault: false))
            .Concat(OfTheNumber.SelectMany(r => ProblemsOf(r.Method, BodyOf(Code(r.File), r.Method), "(?:IpFactCodes|IpRenewalDecisionRules)", Numbers, mayHaveDefault: true)))
            // The row's reader also gives every member: one it never gives has no row behind it.
            .Concat(ProblemsOf("OutcomeOf", BodyOf(Code(RowReader), OfTheNumber[0].Method), "RenewalPeriodOutcome", Members, mayHaveDefault: true)).ToList();

        Assert.True(problems.Count == 0, "Give each value its place in the reader (task 405ah):\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "405ah: no server code outside the listed readers names a value of a renewal period's outcome")]
    public void NoOtherReader()
    {
        var found = SourceScan.ServerSourceFiles().Select(f => (File: RelativeOf(f), Path: f)).Where(f => SourceScan.ReadText(f.Path).Contains("RenewalPeriodOutcome.", StringComparison.Ordinal))
            .SelectMany(f => Elsewhere(f.File, Code(f.File))).ToList();

        Assert.True(found.Count == 0, "Add the method to the readers of this guard, with every value named and a test of its answer to each:\n" + string.Join("\n", found));
    }

    [Fact(DisplayName = "405ah: the engine reads the outcome Not paid and never writes it")]
    public void TheEngine_NeverWritesNotPaid()
    {
        var files = SourceScan.ServerSourceFiles().Select(RelativeOf).Where(f => EngineFolders.Any(folder => f.StartsWith(folder, StringComparison.Ordinal))).ToList();
        Assert.True(files.Count > 200, "The engine's sources were not found.");
        var found = files.SelectMany(f => Writes(f, Code(f))).ToList();

        Assert.True(found.Count == 0, "Only IP writes this outcome; the engine reads it:\n" + string.Join("\n", found));
        Assert.Contains(files, f => Code(f).Contains("OutcomeNotPaid", StringComparison.Ordinal)); // the scan sees the value where it is read
    }

    // ── the check itself ──

    private static readonly string Sample = """
        private static bool IsPaid(RenewalPeriodOutcome outcome) => outcome switch
        {
            RenewalPeriodOutcome.Paid => true,
            RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.NotPaid => false,
        };
        private static bool Next(int n) => n switch { 1 => true, _ => false };
        """.ReplaceLineEndings("\n");

    private static readonly string[] Three = ["NoOutcome", "Paid", "NotPaid"];

    [Fact(DisplayName = "405ah control: a member left out, a name that only starts like one, and a default arm fire; the next method's default arm and a comment do not")]
    public void Control_AReader()
    {
        const string method = "IsPaid(RenewalPeriodOutcome outcome)";
        IEnumerable<string> Of(string code) => ProblemsOf(method, BodyOf(SourceScan.CodeText(code.Split('\n')), method), "RenewalPeriodOutcome", Three, mayHaveDefault: false);

        Assert.Empty(Of(Sample));
        Assert.Contains("does not name NotPaid", Assert.Single(Of(Sample.Replace(" or RenewalPeriodOutcome.NotPaid", "", StringComparison.Ordinal))), StringComparison.Ordinal);
        Assert.Contains("does not name NotPaid", Assert.Single(Of(Sample.Replace(".NotPaid =>", ".NotPaidYet =>", StringComparison.Ordinal))), StringComparison.Ordinal);
        Assert.Contains("does not name NotPaid", Assert.Single(Of(Sample.Replace(" or RenewalPeriodOutcome.NotPaid => false,", " => false, // RenewalPeriodOutcome.NotPaid", StringComparison.Ordinal))), StringComparison.Ordinal);
        Assert.Contains("default arm", Assert.Single(Of(Sample.Replace("=> false,\n", "=> false,\n    _ => false,\n", StringComparison.Ordinal))), StringComparison.Ordinal);
        Assert.Contains("default arm", Assert.Single(Of(Sample.Replace("=> false,\n", "=> false,\n    default: return false;\n", StringComparison.Ordinal))), StringComparison.Ordinal);
        Assert.Contains("default arm", Assert.Single(Of(Sample.Replace("=> false,\n", "=> false, _ => false\n", StringComparison.Ordinal))), StringComparison.Ordinal);
        Assert.Contains("was not found", Assert.Single(Of(Sample.Replace("IsPaid(", "HasPayment(", StringComparison.Ordinal))), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405ah control: a value named outside the listed methods fires, in a listed file and in another; the listed ones and the period with no row do not")]
    public void Control_AnotherReader()
    {
        Assert.Empty(Elsewhere(Fingerprint, Sample));
        Assert.Single(Elsewhere(Fingerprint, Sample + "\nprivate static bool IsLate(RenewalPeriodOutcome o) => o is RenewalPeriodOutcome.NotPaid;"));
        Assert.Equal(3, Elsewhere("src/server/api/Sprk.Bff.Api/Services/Rules/New.cs", Sample).Count);
        Assert.Empty(Elsewhere(InputsReader, "own is null ? null : RenewalPeriodOutcome.NoOutcome;"));
        Assert.Single(Elsewhere(InputsReader, "own is null ? null : RenewalPeriodOutcome.NotPaid;"));
    }

    [Theory(DisplayName = "405ah control: the value in a write fires, by its name, its number or its contract code; a comparison, a switch arm and another list's same number do not")]
    [InlineData("row[Column] = new OptionSetValue((int)IpFactCodes.OutcomeNotPaid);", true)]
    [InlineData("var outcome = IpFactCodes.OutcomeNotPaid;", true)]
    [InlineData("await writer.RecordAsync(id, IpFactCodes.OutcomeNotPaid, ct);", true)]
    [InlineData("row[Column] = new OptionSetValue(100000006);", true)]
    [InlineData("row[Column] = new OptionSetValue(100_000_006);", true)]
    [InlineData("request.Outcome = \"NOT_PAID\";", true)]
    [InlineData("ContentCompletionOutcome.Waived => 100000006,", true)]
    [InlineData("outcome == IpFactCodes.OutcomeNotPaid ? a : b", false)]
    [InlineData("IpFactCodes.OutcomeNotPaid => RenewalPeriodOutcome.NotPaid,", false)]
    [InlineData("IpFactCodes.OutcomeNotPaid or IpFactCodes.OutcomeAbandoned => false,", false)]
    [InlineData("ContentCompletionOutcome.NotApplicable => 100000006,", false)]
    [InlineData("row[Column] = new OptionSetValue(1000000061);", false)]
    public void Control_AWrite(string code, bool fires) => Assert.Equal(fires, Writes(ClosureGroup, code).Count > 0);

    [Fact(DisplayName = "405l control: the same number in the kinds of a renewal check row does not fire in its own file; it fires in another file, and any other use fires there")]
    public void Control_ARenewalCheckRowKind()
    {
        Assert.Empty(Writes(RenewalCheckColumns, "IdentityAlert = 100000006,"));
        Assert.Single(Writes(ClosureGroup, "IdentityAlert = 100000006,"));
        Assert.Single(Writes(RenewalCheckColumns, "IdentityAlert = 100000006, row[Column] = new OptionSetValue(100000006);"));
        Assert.Single(Writes(RenewalCheckColumns, "NotPaid = 100000006,"));
    }

    // ── the scan ──

    private static string Code(string file) => SourceScan.CodeText(SourceScan.ReadLines(Path.Combine(SourceScan.RepoRoot, file.Replace('/', Path.DirectorySeparatorChar))));

    private static string RelativeOf(string file) => SourceScan.Relative(file).Replace('\\', '/');

    /// <summary>The block after the one declaration that reads <paramref name="method"/>; null when it is not there once.</summary>
    private static (int Start, int End)? BlockOf(string code, string method)
    {
        var at = code.IndexOf(method, StringComparison.Ordinal);
        if (at < 0 || code.IndexOf(method, at + 1, StringComparison.Ordinal) >= 0 || code.IndexOf('{', at) is var open && open < 0)
            return null;
        for (var (i, depth) = (open, 0); i < code.Length; i++)
        {
            depth += code[i] == '{' ? 1 : code[i] == '}' ? -1 : 0;
            if (depth == 0)
                return (open, i + 1);
        }

        return null;
    }

    private static string? BodyOf(string code, string method) => BlockOf(code, method) is var (start, end) ? code[start..end] : null;

    private static IReadOnlyList<string> ProblemsOf(string method, string? body, string type, IReadOnlyList<string> values, bool mayHaveDefault)
    {
        if (body is null)
            return [method + " was not found once; name the reader as it is now."];
        var problems = values.Where(v => !Regex.IsMatch(body, @"\b" + type + @"\." + v + @"\b", RegexOptions.CultureInvariant)).Select(v => method + " does not name " + v + ".").ToList();
        if (!mayHaveDefault && Regex.IsMatch(body, @"\b_\s*=>|\bdefault\s*:", RegexOptions.CultureInvariant))
            problems.Add(method + " has a default arm.");
        return problems;
    }

    /// <summary>Where <paramref name="code"/> names a member outside the listed methods. A period with no row has no outcome: the inputs' reader says so.</summary>
    private static IReadOnlyList<string> Elsewhere(string file, string code)
    {
        var listed = Readers.Concat(OfTheNumber).Where(r => r.File == file).Select(r => BlockOf(code, r.Method)).OfType<(int Start, int End)>().ToList();
        return Regex.Matches(code, @"\bRenewalPeriodOutcome\.(\w+)", RegexOptions.CultureInvariant)
            .Where(m => !listed.Any(b => b.Start <= m.Index && m.Index < b.End) && !(file == InputsReader && m.Groups[1].Value == nameof(RenewalPeriodOutcome.NoOutcome)))
            .Select(m => file + ":" + SourceScan.LineOf(code, m.Index) + " names " + m.Groups[1].Value).ToList();
    }

    /// <summary>Where <paramref name="code"/> has the value in anything but a comparison or a switch arm that reads it.</summary>
    private static IReadOnlyList<string> Writes(string file, string code)
    {
        var read = new Regex(@"==\s*IpFactCodes\.OutcomeNotPaid\b|\bIpFactCodes\.OutcomeNotPaid\s*(?==>|\bor\b)", RegexOptions.CultureInvariant);
        if (file == ClosureGroup) // the same number in the list of a Task's closing outcomes
            code = code.Replace("ContentCompletionOutcome.NotApplicable => 100000006", string.Empty, StringComparison.Ordinal);
        if (file == RenewalCheckColumns) // the same number in the list of the kinds of a sprk_renewalcheck row
            code = code.Replace("IdentityAlert = 100000006", string.Empty, StringComparison.Ordinal);
        code = read.Replace(code, m => new string(' ', m.Length));
        return Regex.Matches(code, @"\bOutcomeNotPaid\b|\b100_?000_?006\b|""NOT_PAID""", RegexOptions.CultureInvariant)
            .Select(m => file + ":" + SourceScan.LineOf(code, m.Index) + " has " + m.Value).ToList();
    }
}
