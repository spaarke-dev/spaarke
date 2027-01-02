using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 064a (063 uac-r2 condition (d); uac-r2 U5): the eight W5-only columns of <c>sprk_iprenewal</c> (decision, actor,
/// decided by, decided on, reason, outcome, pipeline, paid on) are named only where the table says. A source scan of every server file that
/// deals with the renewal table (names <c>sprk_iprenewal</c>, <c>IpRenewalPeriodWriter.Table</c>, <c>IpRenewalDecisionRules</c>, or lives in
/// <c>Services/Ip/Renewals</c>): any of the eight as a literal (plain, <c>@odata.bind</c> or <c>_x_value</c>) or as an
/// <c>IpRenewalDecisionRules</c> column constant, outside <see cref="Allowed"/>, fails.
/// </summary>
/// <remarks>
/// <para><b>Who may name them</b> (task-064-notes.md §7):</para>
/// <list type="bullet">
/// <item><c>IpRenewalDecisionRules</c> and <c>IpRenewalDecisionWriter</c> (W5): write.</item>
/// <item><c>IpRenewalPeriodWriter</c> (W3): <c>sprk_outcome</c> only, at create (paid by another channel).</item>
/// <item><c>IpRenewalRules</c>: classification (refused on every generic update).</item>
/// <item><c>IpFactRows</c> (Spaarke.Rules.Data): the outcome and the paid date, for the renewal fact <c>IpFactSource</c> reads. <c>IpFactSource</c> names none itself.</item>
/// <item><c>RecordTableRules.Ip.cs</c>: the writer-only and mapping-protected sets.</item>
/// <item><c>IpRenewalRowReader.cs</c> (rules-engine task 405b): reads <c>sprk_outcome</c>, <c>sprk_paidon</c> and <c>sprk_decidedon</c> of one period's own row, never writes them.
/// Task 405n: also <c>sprk_decision</c>, <c>sprk_decisionactor</c> and <c>sprk_pipeline</c>, to tell which outcome a row holds and who decided it (a
/// standing abandonment, a person's, a lapse) when a renewal plan is compared with what it was made from and just before a Task of the period is created.
/// Task 405ad: also <c>sprk_decidedbyid</c>, beside <c>sprk_decidedon</c>, to tell a period a person closed as paid by another channel from one created that way.
/// Held to that (<see cref="ReadOnlyFiles"/>): a column may stand only in a <c>ColumnSet</c> or a <c>GetAttributeValue</c>. Who may call the reader, and who
/// may take more than the state and the outcome from it, is pinned below from the compiled IL.</item>
/// <item><c>IpUnfinishedList.cs</c> (the administrators' list): <c>sprk_outcome</c>, only as the column of a query's condition, to find the periods that were not paid.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire controls (a new file naming a column, in each form; W3 naming a second
/// W5 column; the engine's reader naming an eighth column, or one of its seven in anything but a read; a type outside its listed callers that reads the row, or takes
/// one of its dates or its zone; a type other than the daily check's reader that calls the read made for the check, or a type outside the check that takes a date, a rule
/// or the zone of one of its rows) and must-not-fire controls (a file that names the columns of another table; a comment; the real tree). Also pinned: all eight
/// are in the renewal's <c>WriterOnlyColumns</c> and <c>MappingProtectedColumns</c> (uac-r2 U5).
/// </remarks>
public sealed class IpRenewalW5ColumnGuardTests
{
    private const string AllColumns = "*";

    private const string UnfinishedList = "src/server/api/Sprk.Bff.Api/Services/Ip/IpUnfinishedList.cs";

    /// <summary>File (repo-relative, forward slashes) → the W5 columns it may name (<see cref="AllColumns"/>: all eight).</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> Allowed = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalDecisionRules.cs"] = All(),
        ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalDecisionWriter.cs"] = All(),
        // W3 names sprk_outcome at create; task 064g: it READS sprk_decision (after_abandon on the current decision) and never writes it
        // (IpRenewalPeriodWriterCallerGuardTests pins what W3 writes).
        ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalPeriodWriter.cs"] = new HashSet<string>(StringComparer.Ordinal) { "sprk_outcome", "sprk_decision" },
        ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalRules.cs"] = All(),
        ["src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordTableRules.Ip.cs"] = All(),
        // Rules-engine task 405b (uac-r2 rulings of 2026-12-22, items 3 and 6): how one period ended and when it was paid or decided, from IP's own row of that right
        // and period, for the close of a renewal Task, for IP's completion raise and for a period the plan says is paid by another channel. A read; the write stays W5's (IpRenewalDecisionWriterCallerGuardTests).
        // Task 405n: the decision, its actor and the pipeline too, read only, for the comparison before a renewal write and the last look before a Task.
        // Task 405ad: who decided it, for the same comparison, which now reads the day of the decision too.
        ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/IpRenewalRowReader.cs"] = new HashSet<string>(StringComparer.Ordinal)
        {
            "sprk_outcome", "sprk_paidon", "sprk_decidedon", "sprk_decision", "sprk_decisionactor", "sprk_pipeline", "sprk_decidedbyid",
        },
        // Close a renewal period by hand, slice S4: asks the metadata whether each of the eight is field-secured and readable, and reads and writes no row
        // (TheAvailabilityCheck_TouchesNoRow).
        ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalCloseAvailability.cs"] = All(),
        // The administrators' list finds the periods with the outcome Not paid. A condition of a query, and nothing else (ReadOnlyFiles).
        [UnfinishedList] = new HashSet<string>(StringComparer.Ordinal) { "sprk_outcome" },
        // The history of a right is judged by the outcome of its rows: the library declares that column and asks for it, and names no other.
        [RulesDataLibrary.Folder + "IpRenewalRowColumns.cs"] = new HashSet<string>(StringComparer.Ordinal) { "sprk_outcome" },
        // The renewal fact: the outcome and the paid date of a row that was read, and the list a reader asks for them with.
        [RulesDataLibrary.Folder + "IpFactRows.cs"] = new HashSet<string>(StringComparer.Ordinal) { "sprk_outcome", "sprk_paidon" },
        [RulesDataLibrary.Folder + "IpRenewalHistorySource.cs"] = new HashSet<string>(StringComparer.Ordinal) { "sprk_outcome" },
    };

    [Fact(DisplayName = "IP renewal W5 columns: the availability check names the columns and calls no Dataverse member itself")]
    public void TheAvailabilityCheck_TouchesNoRow()
    {
        var called = IlCallScan.MethodReferences(IlCallScan.WithNested(typeof(IpRenewalCloseAvailability)))
            .Where(r => r.Target.DeclaringType == typeof(IGenericEntityService) || r.Target.DeclaringType == typeof(DataverseWebApiClient))
            .Select(r => r.Target.Name).ToList();

        Assert.True(called.Count == 0, "IpRenewalCloseAvailability asks through the metadata read and the read proof only: " + string.Join(", ", called));
        // Must fire: the W5 writer, whose calls the same scan sees.
        Assert.Contains(IlCallScan.MethodReferences(IlCallScan.WithNested(typeof(IpRenewalDecisionWriter))),
            r => r.Target.DeclaringType == typeof(IGenericEntityService));
    }

    /// <summary>The allowed files that only read: each may name its column in a <see cref="ReadForm"/> (<see cref="UnfinishedList"/>: in a
    /// <see cref="ConditionForm"/>) and nowhere else (uac-r2, 2026-12-22).</summary>
    internal static readonly IReadOnlySet<string> ReadOnlyFiles = new HashSet<string>(StringComparer.Ordinal)
    {
        "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/IpRenewalRowReader.cs",
        UnfinishedList,
    };

    /// <summary>The two forms a read takes: a column asked for, and its value taken from a row.</summary>
    private static readonly Regex ReadForm = new(@"new ColumnSet\([^()]*\)|\.GetAttributeValue<[^()>]*>\([^()]*\)", RegexOptions.CultureInvariant);

    /// <summary>The column a query's condition is about: its first argument.</summary>
    private static readonly Regex ConditionForm = new(@"\.AddCondition\([^(),]*,", RegexOptions.CultureInvariant);

    private static IReadOnlySet<string> All() => new HashSet<string>(StringComparer.Ordinal) { AllColumns };

    private static readonly Regex Literal = new(
        "\"(?:_)?(?<c>" + string.Join("|", IpRenewalDecisionRules.W5Columns.Select(Regex.Escape)) + ")(?:_value|@odata\\.bind)?\"",
        RegexOptions.CultureInvariant);

    private static readonly Regex Constant = new(
        @"(?:IpRenewalDecisionRules|IpRenewalPeriodWriter|IpRenewalRowColumns)\.(?<n>DecisionColumn|DecisionActorColumn|DecidedByColumn|DecidedOnColumn|DecisionReasonColumn|OutcomeColumn|PipelineColumn|PaidOnColumn|W5Columns)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex RenewalScope = new(
        @"sprk_iprenewal\b|IpRenewal(?:PeriodWriter|RowIdCheck)\.Table\b|IpRenewalDecisionRules\b|IpRenewalRowColumns\b|IpRenewalHistorySource\b", RegexOptions.CultureInvariant);

    /// <summary>The folders whose files are held to <see cref="Allowed"/> whatever they name.</summary>
    private static readonly string[] RenewalFolders = ["/Services/Ip/Renewals/", "/" + RulesDataLibrary.Folder];

    private static readonly IReadOnlyDictionary<string, string> ColumnOfConstant = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["DecisionColumn"] = "sprk_decision",
        ["DecisionActorColumn"] = "sprk_decisionactor",
        ["DecidedByColumn"] = "sprk_decidedbyid",
        ["DecidedOnColumn"] = "sprk_decidedon",
        ["DecisionReasonColumn"] = "sprk_decisionreason",
        ["OutcomeColumn"] = "sprk_outcome",
        ["PipelineColumn"] = "sprk_pipeline",
        ["PaidOnColumn"] = "sprk_paidon",
        ["W5Columns"] = AllColumns,
    };

    /// <summary>The W5 column names each in-scope file of <paramref name="code"/> (path → comment-free code) names outside <see cref="Allowed"/>.</summary>
    internal static List<string> Violations(IReadOnlyDictionary<string, string> code)
    {
        var problems = new List<string>();
        foreach (var (path, text) in code)
        {
            var relative = path.Replace('\\', '/');
            if (!InScope(relative, text))
                continue;

            var allowed = Allowed.FirstOrDefault(a => relative.EndsWith(a.Key, StringComparison.Ordinal)).Value ?? new HashSet<string>();
            foreach (var column in ColumnsNamed(text))
            {
                if (!allowed.Contains(AllColumns) && !allowed.Contains(column))
                    problems.Add($"{relative} names the W5-only column {column}");
            }

            if (ReadOnlyFiles.Any(f => relative.EndsWith(f, StringComparison.Ordinal)))
            {
                var read = relative.EndsWith(UnfinishedList, StringComparison.Ordinal) ? ConditionForm : ReadForm;
                problems.AddRange(ColumnsNamed(read.Replace(text, string.Empty)).Where(allowed.Contains)
                    .Select(column => $"{relative} may only read the W5-only column {column}"));
            }
        }

        return problems;
    }

    private static bool InScope(string relative, string text) =>
        RenewalFolders.Any(f => ("/" + relative).Contains(f, StringComparison.Ordinal)) || RenewalScope.IsMatch(text);

    /// <summary>The W5 columns this guard reads in a file: none when the file is out of its scope.</summary>
    internal static IReadOnlyList<string> ColumnsSeen(string relative, string text) => InScope(relative, text) ? ColumnsNamed(text).ToList() : [];

    private static IEnumerable<string> ColumnsNamed(string text) =>
        Literal.Matches(text).Select(m => m.Groups["c"].Value)
            .Concat(Constant.Matches(text).Select(m => ColumnOfConstant[m.Groups["n"].Value]))
            .Distinct(StringComparer.Ordinal);

    [Fact(DisplayName = "IP renewal W5 (uac-r2 U5): the W5-only columns are named only by W5, W3 (outcome at create), the rules, the fact source and the registry")]
    public void TheW5ColumnsAreNamedOnlyWhereAllowed()
    {
        var code = SourceScan.ServerSourceFiles().ToDictionary(f => f, f => SourceScan.CodeText(File.ReadAllLines(f)), StringComparer.Ordinal);
        Assert.True(code.Count > 500, $"Only {code.Count} server files scanned; the scan is looking at the wrong folder.");

        var problems = Violations(code);
        Assert.True(problems.Count == 0, "Only W5 writes a renewal's decision, outcome, pipeline and paid-on (contract §3.6):\n  " + string.Join("\n  ", problems));

        // The files that only read name every column of their list: a column nobody reads any more leaves the list (uac-r2, 2026-12-22).
        foreach (var file in ReadOnlyFiles)
            Assert.Equal(Allowed[file].Order(StringComparer.Ordinal), ColumnsNamed(code.Single(c => c.Key.Replace('\\', '/').EndsWith(file, StringComparison.Ordinal)).Value).Order(StringComparer.Ordinal));

        // No stale allow entry: each allowed file exists.
        Assert.Empty(ReadOnlyFiles.Except(Allowed.Keys, StringComparer.Ordinal));
        foreach (var file in Allowed.Keys)
            Assert.True(File.Exists(Path.Combine(SourceScan.RepoRoot, file)), $"{file} is allowed but does not exist (renamed? update Allowed)");
    }

    [Fact(DisplayName = "IP renewal W5 guard controls: a new file naming a column (each form) and W3 naming a second column fire; another table and a comment do not")]
    public void Controls()
    {
        var problems = Violations(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/NewPath.cs"] = "row[\"sprk_decision\"] = 1;",
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Other.cs"] = "var t = \"sprk_iprenewal\"; body[\"sprk_decidedbyid@odata.bind\"] = x; var v = \"_sprk_decidedbyid_value\";",
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Third.cs"] = "var t = IpRenewalPeriodWriter.Table; row[IpRenewalDecisionRules.PipelineColumn] = p;",
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalPeriodWriter.cs"] = "row[\"sprk_outcome\"] = o; row[\"sprk_paidon\"] = d;",
            ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/IpRenewalRowReader.cs"] =
                "var t = IpRenewalPeriodWriter.Table; q = new ColumnSet(IpRenewalDecisionRules.OutcomeColumn, IpRenewalDecisionRules.DecisionReasonColumn);",
            // The close goes through the reader; it names no column itself, not even to read.
            ["src/server/api/Sprk.Bff.Api/Services/Rules/Closures/ClosureService.Renewal.cs"] =
                "var t = IpRenewalPeriodWriter.Table; q = new ColumnSet(IpRenewalDecisionRules.OutcomeColumn);",
            // Must not fire: another table's columns of the same name (no renewal in the file); W3's own outcome.
            ["src/server/api/Sprk.Bff.Api/Services/Signals/DecisionRecordWriter.cs"] = "e[\"sprk_decidedon\"] = now; e[\"sprk_outcome\"] = 1;",
        });

        Assert.Contains("src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/NewPath.cs names the W5-only column sprk_decision", problems);
        Assert.Contains("src/server/api/Sprk.Bff.Api/Services/Ip/Other.cs names the W5-only column sprk_decidedbyid", problems);
        Assert.Contains("src/server/api/Sprk.Bff.Api/Services/Ip/Third.cs names the W5-only column sprk_pipeline", problems);
        Assert.Contains("src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalPeriodWriter.cs names the W5-only column sprk_paidon", problems);
        Assert.Contains("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/IpRenewalRowReader.cs names the W5-only column sprk_decisionreason", problems);
        Assert.Contains("src/server/api/Sprk.Bff.Api/Services/Rules/Closures/ClosureService.Renewal.cs names the W5-only column sprk_outcome", problems);
        Assert.Equal(6, problems.Count);

        // A comment is not code (SourceScan.CodeText strips it).
        Assert.Empty(Violations(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/Doc.cs"] = SourceScan.CodeText(["// row[\"sprk_decision\"] is W5's"]),
        }));
    }

    [Fact(DisplayName = "IP renewal W5 guard controls, the library Spaarke.Rules.Data: a file of it naming a W5 column, its column source naming a second one, and a BFF file naming one through the library's or W3's constant fire; the outcome in its two files does not")]
    public void Controls_TheLibrary()
    {
        static List<string> Of(string path, string code) => Violations(new Dictionary<string, string>(StringComparer.Ordinal) { [path] = code });
        const string Bff = "src/server/api/Sprk.Bff.Api/Services/Ip/Fourth.cs";

        Assert.Equal([$"{RulesDataLibrary.Folder}NewReader.cs names the W5-only column sprk_paidon"], Of(RulesDataLibrary.Folder + "NewReader.cs", "var c = \"sprk_paidon\";"));
        Assert.Equal([$"{RulesDataLibrary.Folder}IpRenewalHistorySource.cs names the W5-only column sprk_decision"],
            Of(RulesDataLibrary.Folder + "IpRenewalHistorySource.cs", "var a = IpRenewalRowColumns.OutcomeColumn; var b = \"sprk_decision\";"));
        Assert.Equal([$"{Bff} names the W5-only column sprk_outcome"], Of(Bff, "var c = IpRenewalRowColumns.OutcomeColumn;"));
        Assert.Equal([$"{Bff} names the W5-only column sprk_outcome"], Of(Bff, "var t = IpRenewalRowIdCheck.Table; var c = IpRenewalPeriodWriter.OutcomeColumn;"));
        // A file that hands columns to the library's reads is in scope by that alone.
        Assert.Equal([$"{Bff} names the W5-only column sprk_decisionreason"],
            Of(Bff, "await IpRenewalHistorySource.ReadRowsAsync(entities, rights, [\"sprk_decisionreason\"], ct);"));

        Assert.Empty(Of(RulesDataLibrary.Folder + "IpRenewalRowColumns.cs", "internal const string OutcomeColumn = \"sprk_outcome\";"));
        Assert.Empty(Of(RulesDataLibrary.Folder + "IpRenewalHistorySource.cs", "var a = IpRenewalRowColumns.OutcomeColumn;"));
        Assert.Empty(Of(Bff, "var c = IpRenewalRowColumns.PeriodColumn;"));
    }

    [Theory(DisplayName = "IP renewal W5 guard controls, the columns of the engine's reader (uac-r2, 2026-12-22): a write in any form, or a name kept for later, fires; the two read forms do not")]
    [InlineData("row[IpRenewalDecisionRules.OutcomeColumn] = paid;", true)]
    [InlineData("row[IpRenewalDecisionRules.PaidOnColumn] = paid;", true, "sprk_paidon")]
    [InlineData("row[IpRenewalDecisionRules.DecidedOnColumn] = now;", true, "sprk_decidedon")]
    [InlineData("row[IpRenewalDecisionRules.DecisionColumn] = abandon;", true, "sprk_decision")]
    [InlineData("row[IpRenewalDecisionRules.DecisionActorColumn] = standing;", true, "sprk_decisionactor")]
    [InlineData("row[IpRenewalDecisionRules.PipelineColumn] = lapsed;", true, "sprk_pipeline")]
    [InlineData("row[IpRenewalDecisionRules.DecidedByColumn] = person;", true, "sprk_decidedbyid")]
    [InlineData("var person = row.GetAttributeValue<EntityReference>(IpRenewalDecisionRules.DecidedByColumn)?.Id;", false)]
    [InlineData("var who = row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.DecisionActorColumn)?.Value;", false)]
    [InlineData("var day = row.GetAttributeValue<DateTime?>(IpRenewalDecisionRules.PaidOnColumn);", false)]
    [InlineData("var moment = row.GetAttributeValue<DateTime?>(IpRenewalDecisionRules.DecidedOnColumn);", false)]
    [InlineData("row[\"sprk_outcome\"] = paid;", true)]
    [InlineData("row.Attributes.Add(IpRenewalDecisionRules.OutcomeColumn, paid);", true)]
    [InlineData("row.SetAttributeValue(\"sprk_outcome\", paid);", true)]
    [InlineData("var column = IpRenewalDecisionRules.OutcomeColumn;", true)]
    [InlineData("var set = new ColumnSet(IpRenewalDecisionRules.OutcomeColumn); row[IpRenewalDecisionRules.OutcomeColumn] = paid;", true)]
    [InlineData("var set = new ColumnSet(\n    IpRenewalPeriodWriter.RightColumn, IpRenewalDecisionRules.OutcomeColumn);", false)]
    [InlineData("var paid = row.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.OutcomeColumn)?.Value;", false)]
    public void TheReaderOnlyReadsItsColumns(string code, bool fires, string column = "sprk_outcome")
    {
        const string Reader = "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/IpRenewalRowReader.cs";

        var problems = Violations(new Dictionary<string, string>(StringComparer.Ordinal) { [Reader] = "var t = IpRenewalPeriodWriter.Table; " + code });

        Assert.Equal(fires ? [$"{Reader} may only read the W5-only column {column}"] : [], problems);
    }

    [Theory(DisplayName = "IP renewal W5 guard controls, the administrators' list: the outcome as the column of a condition does not fire; a write, a read of its value or another column does")]
    [InlineData("query.Criteria.AddCondition(IpRenewalDecisionRules.OutcomeColumn, ConditionOperator.Equal, 1);", null)]
    [InlineData("row[IpRenewalDecisionRules.OutcomeColumn] = lapsed;", "may only read the W5-only column sprk_outcome")]
    [InlineData("var set = new ColumnSet(IpRenewalDecisionRules.OutcomeColumn);", "may only read the W5-only column sprk_outcome")]
    [InlineData("query.Criteria.AddCondition(other, ConditionOperator.Equal, IpRenewalDecisionRules.OutcomeColumn);", "may only read the W5-only column sprk_outcome")]
    [InlineData("query.Criteria.AddCondition(IpRenewalDecisionRules.PipelineColumn, ConditionOperator.Equal, 1);", "names the W5-only column sprk_pipeline")]
    public void TheListOnlyAsksForTheOutcome(string code, string? problem)
    {
        var problems = Violations(new Dictionary<string, string>(StringComparer.Ordinal) { [UnfinishedList] = "var t = IpRenewalPeriodWriter.Table; " + code });

        Assert.Equal(problem is null ? [] : [$"{UnfinishedList} {problem}"], problems);
    }

    /// <summary>
    /// The types of the BFF, and those of <c>Spaarke.Rules.Data</c> besides <c>IpFactRows</c> itself, that may take the renewal fact's columns or the fact itself from <c>IpFactRows</c>, or that list from <c>IpFactSource</c>: it gives the outcome and
    /// the paid date without a name in the text (uac-r2, 2026-12-31). A new one goes to uac-r2 with its line.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> RenewalFactUsers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["IpFactSource"] = "reads the facts of a right",
        ["IpFactPageReader"] = "reads the facts of a page of rights as a background application; hands on documents, no row",
        ["IpFactReadList"] = "names the columns a run must be able to read; takes no row",
    };

    private static readonly IReadOnlySet<string> RenewalFactParts = new HashSet<string>(StringComparer.Ordinal)
    {
        $"{typeof(IpFactRows).FullName}::{nameof(IpFactRows.RenewalColumns)}",
        $"{typeof(IpFactRows).FullName}::{nameof(IpFactRows.RenewalOf)}",
        $"{typeof(IpFactSource).FullName}::{nameof(IpFactSource.RenewalColumns)}",
    };

    /// <summary>"Type: part" for every outermost type of a compiled file that uses one of <see cref="RenewalFactParts"/>: a call, a method kept as a delegate, or a field.</summary>
    private static List<string> RenewalFactUsesIn(string path) =>
        IlCallScan.FileUses(path).Where(u => u.Target is not null).Select(u => (u.Method, Part: $"{u.Target!.Type}::{u.Target.Member}"))
            .Concat(IlCallScan.FileLoads(path).Where(l => l.OpCode == "ldsfld").Select(l => (l.Method, Part: l.Value)))
            .Where(u => RenewalFactParts.Contains(u.Part))
            .Select(u => $"{u.Method.Split("::")[0].Split('+', '/')[0].Split('.')[^1]}: {u.Part.Split('.')[^1]}")
            .Distinct().Order(StringComparer.Ordinal).ToList();

    [Fact(DisplayName = "IP renewal W5: only the listed types take the renewal fact's columns, or the fact, from Spaarke.Rules.Data")]
    public void OnlyTheListedTypes_TakeTheRenewalFact()
    {
        var users = RenewalFactUsesIn(typeof(Program).Assembly.Location).Concat(RenewalFactUsesIn(typeof(IpFactRows).Assembly.Location))
            .Select(u => u.Split(':')[0]).Where(type => type != nameof(IpFactRows)).Distinct();

        Assert.Equal(RenewalFactUsers.Keys.Order(StringComparer.Ordinal), users.Order(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "IP renewal W5 controls: a taker of either list of the renewal's columns, and one of the fact (called or kept as a delegate), fire; one of another fact does not")]
    public void TheRenewalFactPin_MustFireAndMustNotFire() =>
        Assert.Equal(
            new[]
            {
                "RenewalFactControlColumns: IpFactRows::RenewalColumns", "RenewalFactControlDelegate: IpFactRows::RenewalOf",
                "RenewalFactControlOf: IpFactRows::RenewalOf", "RenewalFactControlSourceColumns: IpFactSource::RenewalColumns",
            },
            RenewalFactUsesIn(typeof(IpRenewalW5ColumnGuardTests).Assembly.Location).Where(u => u.StartsWith("RenewalFactControl", StringComparison.Ordinal)));

    /// <summary>The types that may read a period's row (task 405n: the renewal comparison and its guard), and the ones among them that may take more of it than
    /// <see cref="ForEveryReader"/>.</summary>
    private static readonly Type[] RowReaders =
            [typeof(ClosureService), typeof(IpRenewalCompletionIntake), typeof(RaiseRenewalHandler), typeof(RenewalInputsReader), typeof(RenewalRightGuard),
             typeof(RenewalCheckReader)],
        DateReaders = [typeof(IpRenewalCompletionIntake)];

    /// <summary>What each reader may take from the row: never a date or the zone.</summary>
    private static readonly string[] ForEveryReader = ["get_State", "get_Outcome", "get_FaultType"];

    /// <summary>The outermost types that use the engine's row reader, or a date or the zone it answers, without being on its list.</summary>
    private static List<string> ReaderUsesOutside(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .Select(r => (Caller: IlCallScan.Outermost(r.Caller), r.Target))
            .Where(r => r.Caller != typeof(IpRenewalRowRead) && r.Caller != typeof(IpRenewalRowReader))
            .Select(r => r.Target.DeclaringType == typeof(IpRenewalRowReader) && !RowReaders.Contains(r.Caller) ? $"{r.Caller.Name}: the row"
                : r.Target.DeclaringType == typeof(IpRenewalRowRead) && !ForEveryReader.Contains(r.Target.Name) && !DateReaders.Contains(r.Caller) ? $"{r.Caller.Name}: {r.Target.Name}"
                : null)
            .OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>What any type may take from a row of the daily check's read: which period it is and how it ended. A date, a rule and the zone stay in the check.</summary>
    private static readonly string[] OfACheckRowForEveryone = ["get_Id", "get_Period", "get_PeriodsCovered", "get_Trusted", "get_Outcome", "get_StoredOutcome"];

    /// <summary>
    /// The outermost types that call the read made for the daily check without being its reader, or that are outside the check's namespace and take more of one of its rows than
    /// <see cref="OfACheckRowForEveryone"/> (task 405l).
    /// </summary>
    private static List<string> CheckReadUsesOutside(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .Select(r => (Caller: IlCallScan.Outermost(r.Caller), r.Target))
            .Where(r => r.Caller != typeof(IpRenewalPeriodRow) && r.Caller != typeof(IpRenewalRowReader))
            .Select(r => r.Target.DeclaringType == typeof(IpRenewalRowReader) && r.Target.Name == nameof(IpRenewalRowReader.ReadForCheckAsync) && r.Caller != typeof(RenewalCheckReader)
                    ? $"{r.Caller.Name}: the check's rows"
                : r.Target.DeclaringType == typeof(IpRenewalPeriodRow) && !OfACheckRowForEveryone.Contains(r.Target.Name) && r.Caller.Namespace != typeof(RenewalCheckReader).Namespace
                    ? $"{r.Caller.Name}: {r.Target.Name}"
                : null)
            .OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();

    [Fact(DisplayName = "Rules-engine tasks 405b, 405n and 405l: only the listed types read a period's row through the engine's reader; of one period's read only the intake takes a date or the office zone; the read made for the daily check is called by its reader alone, and a date, a rule or the zone of its rows stays in the check")]
    public void OnlyTheListedCallers_ReadThePeriodsRow()
    {
        var types = typeof(Program).Assembly.GetTypes();

        Assert.Empty(ReaderUsesOutside(types));
        Assert.Empty(CheckReadUsesOutside(types));

        // The scan sees every allowed caller, so an empty answer is not a blind one.
        var callers = IlCallScan.MethodReferences(types).Where(r => r.Target.DeclaringType == typeof(IpRenewalRowReader)).Select(r => IlCallScan.Outermost(r.Caller))
            .Where(c => c != typeof(IpRenewalRowReader)).ToHashSet();
        Assert.True(callers.SetEquals(RowReaders), "Callers found: " + string.Join(", ", callers.Select(c => c.Name)));

        // The same for the check's read and for what the check takes from its rows.
        var ofTheCheck = IlCallScan.MethodReferences(types).Where(r => r.Target.DeclaringType == typeof(IpRenewalRowReader) && r.Target.Name == nameof(IpRenewalRowReader.ReadForCheckAsync))
            .Select(r => IlCallScan.Outermost(r.Caller)).ToHashSet();
        Assert.Equal([typeof(RenewalCheckReader)], ofTheCheck);
        Assert.Contains(IlCallScan.MethodReferences(IlCallScan.WithNested(typeof(RenewalCheckReader))),
            r => r.Target.DeclaringType == typeof(IpRenewalPeriodRow) && r.Target.Name == "get_DueDate");
    }

    [Fact(DisplayName = "Rules-engine task 405l controls: another caller of the daily check's read, and a taker of a date, a rule, the zone or every value of one of its rows, fire; a taker of the period and its outcome does not")]
    public void TheCheckReadPin_MustFireAndMustNotFire()
    {
        Assert.Equal(new[] { "CheckRowControlRead: the check's rows" }, CheckReadUsesOutside(IlCallScan.WithNested(typeof(CheckRowControlRead))));
        Assert.Equal(
            new[] { "CheckRowControlDates: get_DueDate", "CheckRowControlDates: get_HasOfficeZone", "CheckRowControlDates: get_OfficeZoneInvalid",
                "CheckRowControlDates: get_RuleKey", "CheckRowControlDates: get_RuleVersion" },
            CheckReadUsesOutside(IlCallScan.WithNested(typeof(CheckRowControlDates))));
        Assert.Equal(new[] { "CheckRowControlEveryValue: Deconstruct" }, CheckReadUsesOutside(IlCallScan.WithNested(typeof(CheckRowControlEveryValue))));
        Assert.Empty(CheckReadUsesOutside(IlCallScan.WithNested(typeof(CheckRowControlPeriod))));
    }

    [Fact(DisplayName = "Rules-engine task 405b controls: another reader of the row, in an async method or as a delegate, and a taker of each date, of the zone or of every value fire; a reader of the state and the outcome does not")]
    public void TheReaderPin_MustFireAndMustNotFire()
    {
        Assert.Equal(new[] { "RenewalRowControlAsync: the row" }, ReaderUsesOutside(IlCallScan.WithNested(typeof(RenewalRowControlAsync))));
        Assert.Equal(new[] { "RenewalRowControlDelegate: the row" }, ReaderUsesOutside(IlCallScan.WithNested(typeof(RenewalRowControlDelegate))));
        Assert.Equal(
            new[] { "RenewalRowControlDates: get_DecidedOn", "RenewalRowControlDates: get_DueDate", "RenewalRowControlDates: get_OfficeZone",
                "RenewalRowControlDates: get_OfficeZoneInvalid", "RenewalRowControlDates: get_PaidOn" },
            ReaderUsesOutside(IlCallScan.WithNested(typeof(RenewalRowControlDates))));
        Assert.Equal(new[] { "RenewalRowControlEveryValue: Deconstruct" }, ReaderUsesOutside(IlCallScan.WithNested(typeof(RenewalRowControlEveryValue))));
        Assert.Empty(ReaderUsesOutside(IlCallScan.WithNested(typeof(RenewalRowControlState))));
    }

    [Fact(DisplayName = "IP renewal W5 (uac-r2 U5): all eight W5 columns are writer-only and mapping-protected on sprk_iprenewal")]
    public void TheW5ColumnsAreWriterOnlyAndMappingProtected()
    {
        var rule = RecordTableRules.All.Single(r => r.Table == "sprk_iprenewal");

        Assert.Empty(IpRenewalDecisionRules.W5Columns.Where(c => !rule.WriterOnlyColumns.Contains(c)));
        Assert.Empty(IpRenewalDecisionRules.W5Columns.Where(c => !rule.MappingProtectedColumns.Contains(c)));
    }

    [Fact(DisplayName = "IP renewal W5 (uac-r2 review 1, F4): the standing instruction columns are writer-only and mapping-protected on the family and the right")]
    public void TheInstructionColumnsAreWriterOnlyAndMappingProtected()
    {
        Assert.Equal(
            new[]
            {
                "sprk_renewalinstruction", "sprk_renewalinstructionfromperiod", "sprk_renewalscope",
                "sprk_renewalservicestartdate", "sprk_renewalinstructionsetby", "sprk_renewalinstructionseton",
            },
            IpRenewalDecisionWriter.InstructionColumns);
        foreach (var table in new[] { "sprk_ipfamily", "sprk_ipright" })
        {
            var rule = RecordTableRules.All.Single(r => r.Table == table);

            Assert.Empty(IpRenewalDecisionWriter.InstructionColumns.Where(c => !rule.WriterOnlyColumns.Contains(c)));
            Assert.Empty(IpRenewalDecisionWriter.InstructionColumns.Where(c => !rule.MappingProtectedColumns.Contains(c)));
        }
    }
}

/// <summary>MUST FIRE: an awaited read of the row in an async method.</summary>
internal static class RenewalRowControlAsync
{
    internal static async Task<bool> Run(IGenericEntityService dataverse, Guid right, CancellationToken ct) =>
        (await IpRenewalRowReader.ReadAsync(dataverse, right, 1, right, ct).ConfigureAwait(false)).State == IpRenewalRowState.Found;
}

/// <summary>MUST FIRE: the read kept as a delegate.</summary>
internal static class RenewalRowControlDelegate
{
    internal static Func<IGenericEntityService, Guid, int, Guid, CancellationToken, Task<IpRenewalRowRead>> Run() => IpRenewalRowReader.ReadAsync;
}

/// <summary>MUST FIRE: each date and the zone of a row it was handed.</summary>
internal static class RenewalRowControlDates
{
    internal static object?[] Run(IpRenewalRowRead row) => [row.PaidOn, row.DecidedOn, row.DueDate, row.OfficeZone, row.OfficeZoneInvalid];
}

/// <summary>MUST FIRE: every value of a row it was handed, by deconstruction.</summary>
internal static class RenewalRowControlEveryValue
{
    internal static long? Run(IpRenewalRowRead row)
    {
        var (_, outcome, _, _, _, _, _, _) = row;
        return outcome;
    }
}

/// <summary>MUST NOT FIRE: the state and the outcome of a row it was handed.</summary>
internal static class RenewalRowControlState
{
    internal static bool Run(IpRenewalRowRead row) => row.State == IpRenewalRowState.Found && row.Outcome is null;
}

/// <summary>MUST FIRE: the columns of the renewal fact, for a query of its own.</summary>
internal static class RenewalFactControlColumns
{
    internal static ColumnSet Run() => new([.. IpFactRows.RenewalColumns]);
}

/// <summary>MUST FIRE: the same list through the fact source.</summary>
internal static class RenewalFactControlSourceColumns
{
    internal static int Run() => IpFactSource.RenewalColumns.Count;
}

/// <summary>MUST FIRE: the fact of a row it was handed.</summary>
internal static class RenewalFactControlOf
{
    internal static DateOnly? Run(Entity row) => IpFactRows.RenewalOf(row).PaidOn;
}

/// <summary>MUST FIRE: the function kept as a delegate.</summary>
internal static class RenewalFactControlDelegate
{
    internal static Func<Entity, object> Run() => IpFactRows.RenewalOf;
}

/// <summary>MUST NOT FIRE: another fact, with its columns.</summary>
internal static class RenewalFactControlOffice
{
    internal static (int Columns, string? Code) Run(Entity row) => (IpFactRows.OfficeColumns.Count, IpFactRows.OfficeOf(row).St3Code);
}

/// <summary>MUST FIRE: the read made for the daily check, from another type.</summary>
internal static class CheckRowControlRead
{
    internal static async Task<int> Run(IGenericEntityService dataverse, Guid right, CancellationToken ct) =>
        (await IpRenewalRowReader.ReadForCheckAsync(dataverse, right, ct).ConfigureAwait(false)).AtPeriods.Count;
}

/// <summary>MUST FIRE: the date, the rule and the zone of a row of the check's read.</summary>
internal static class CheckRowControlDates
{
    internal static object?[] Run(IpRenewalPeriodRow row) => [row.DueDate, row.RuleKey, row.RuleVersion, row.HasOfficeZone, row.OfficeZoneInvalid];
}

/// <summary>MUST FIRE: every value of a row of the check's read, by deconstruction.</summary>
internal static class CheckRowControlEveryValue
{
    internal static int Run(IpRenewalPeriodRow row)
    {
        var (_, period, _, _, _, _) = row;
        return period;
    }
}

/// <summary>MUST NOT FIRE: which period a row is of and how it ended.</summary>
internal static class CheckRowControlPeriod
{
    internal static object?[] Run(IpRenewalPeriodRow row) => [row.Id, row.Period, row.PeriodsCovered, row.Trusted, row.Outcome, row.StoredOutcome];
}
