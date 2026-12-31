using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 064h: <c>sprk_iprenewal.sprk_officetimezone</c> is the IANA zone the rules engine resolved from trusted release
/// data. W3 writes it (and reads it, to judge a re-send); W5 only READS it, to judge the office-local lapse date. A source scan of every
/// server file that deals with the renewal table (names <c>sprk_iprenewal</c>, <c>IpRenewalPeriodWriter.Table</c>,
/// <c>IpRenewalDecisionRules</c>, <c>IpRenewalPeriodWriter.OfficeZoneColumn</c>, or lives in <c>Services/Ip/Renewals</c>): any naming of the
/// column (the literal, or the constant) outside <see cref="Allowed"/> fails, and a file allowed to read it only fails if it writes it.
/// </summary>
/// <remarks>
/// <para><b>Who may name it:</b></para>
/// <list type="bullet">
/// <item><c>IpRenewalPeriodWriter</c> (W3): declares it; reads and writes it.</item>
/// <item><c>IpRenewalDecisionWriter</c> (W5): reads it into the row it judges; <b>never writes it</b>.</item>
/// <item><c>IpRenewalRowReader</c> (rules-engine task 405b): reads it of one period's own row, for the date of a lapse; <b>never writes it</b>.</item>
/// <item><c>IpRenewalRules</c>: the classification of the column as not user-editable.</item>
/// <item><c>RecordTableRules.Ip.cs</c>: the writer-only and mapping-protected sets.</item>
/// </list>
/// <para><b>What a reader may use it for</b> (uac-r2 2026-12-22). A row can hold <c>IpOfficeLocalDate.UnconfirmedOfficeZoneId</c>, the last zone on
/// earth to end a day, while nobody has confirmed the office's zone. It answers only "has this date passed?": W3 (which zone to store) and W5's
/// lapse-date close. A reader that says how much time is left, that a payment is still in time, or that dates a lapse Action treats it as no zone
/// (<c>IpOfficeLocalDate.HasConfirmedZone</c>). <b>A new entry in <see cref="Allowed"/> states which side it needs</b>, here and in
/// <c>ip-fact-contract-v1.md</c> 3.3.</para>
/// The engine Task's stamp of the same name on <c>sprk_event</c> is another table's column: files that do not deal with the renewal table
/// (the rules engine's) are out of scope. Also pinned: the column is writer-only and mapping-protected on the renewal, and W3's
/// <c>EngineColumns</c> holds it.
/// <para><b>The columns of a period's lapse date</b> (task 064c-4, uac-r2). A standing Abandon that can no longer be opened again counts as settled by the
/// period's due date, grace end, office zone and number. W3 alone writes them: no server file that deals with the renewal table writes one of them
/// (<see cref="OtherWriters"/>), the registry refuses each to every create, update, import and field mapping, and the by-hand form has them locked and in
/// the list of secured columns.</para>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire controls (a new file naming the column in each form; W5 writing it in
/// each write form) and must-not-fire controls (W3 writing it; W5 reading it; the engine's Event column; a comment; the real tree).
/// </remarks>
public sealed class IpRenewalOfficeZoneColumnGuardTests
{
    private const string Column = "sprk_officetimezone";

    internal enum Use
    {
        /// <summary>W3: writes and reads the column.</summary>
        Writer,

        /// <summary>W5 and the engine's row reader: read it; a write form fails.</summary>
        ReaderOnly,

        /// <summary>Names it in a declaration (the classification, the registry): a dictionary key or list entry, not a Dataverse write.</summary>
        Declares,
    }

    /// <summary>File (repo-relative, forward slashes) → how it may name the column.</summary>
    internal static readonly IReadOnlyDictionary<string, Use> Allowed = new Dictionary<string, Use>(StringComparer.Ordinal)
    {
        ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalPeriodWriter.cs"] = Use.Writer,
        ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalDecisionWriter.cs"] = Use.ReaderOnly,
        ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/IpRenewalRowReader.cs"] = Use.ReaderOnly,
        ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalRules.cs"] = Use.Declares,
        ["src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordTableRules.Ip.cs"] = Use.Declares,
    };

    private static readonly Regex Named = new(
        "\"(?:_)?" + Column + "(?:_value|@odata\\.bind)?\"|\\bOfficeZoneColumn\\b", RegexOptions.CultureInvariant);

    /// <summary>The column as written in code: the literal, or the constant (qualified or not).</summary>
    private const string ColumnRef = "(?:\"" + Column + "\"|(?:IpRenewalPeriodWriter\\.)?OfficeZoneColumn)";

    /// <summary>The write forms: an indexer assignment, <c>.Add(col, v)</c>, <c>.SetAttributeValue(col, v)</c> and a collection-initializer pair
    /// (<c>Attributes = { { col, v } }</c>, <c>new Entity(t) { { col, v } }</c>), recognised as a pair opened by <c>{ {</c> or <c>, {</c> so
    /// that a plain list of column names (<c>new[] { col, other }</c>) is not one.</summary>
    private static readonly Regex Written = WriteOf(ColumnRef);

    private static Regex WriteOf(string columnRef) => new(
        "\\[\\s*" + columnRef + "\\s*\\]\\s*=(?!=)"
        + "|\\.Add\\(\\s*" + columnRef + "\\s*,"
        + "|\\.SetAttributeValue(?:<[^>()]*>)?\\(\\s*" + columnRef + "\\s*,"
        + "|[{,]\\s*\\{\\s*" + columnRef + "\\s*,",
        RegexOptions.CultureInvariant);

    /// <summary>The columns that tell a period's lapse date and its place in the series, each with W3's constant for it.</summary>
    private static readonly IReadOnlyDictionary<string, string> LapseColumns = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [IpRenewalPeriodWriter.DueDateColumn] = nameof(IpRenewalPeriodWriter.DueDateColumn),
        [IpRenewalPeriodWriter.GraceEndColumn] = nameof(IpRenewalPeriodWriter.GraceEndColumn),
        [IpRenewalPeriodWriter.OfficeZoneColumn] = nameof(IpRenewalPeriodWriter.OfficeZoneColumn),
        [IpRenewalPeriodWriter.PeriodColumn] = nameof(IpRenewalPeriodWriter.PeriodColumn),
    };

    private const string PeriodWriterFile = "src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalPeriodWriter.cs";

    /// <summary>Files that deal with the renewal table and have a write form of one of the columns that writes no renewal: the classification's keys, and writes of
    /// the same column name on another table.</summary>
    private static readonly IReadOnlySet<string> NoRenewalWrite = new HashSet<string>(StringComparer.Ordinal)
    {
        "src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalRules.cs",
    };

    private static bool IsRenewalFile(string path, string text) =>
        path.Contains("/Services/Ip/Renewals/", StringComparison.Ordinal) || RulesDataLibrary.IsSource(path) || text.Contains("IpRenewalPeriodWriter.", StringComparison.Ordinal)
        || text.Contains("IpRenewalRowIdCheck.", StringComparison.Ordinal) || RenewalScope.IsMatch(text);

    /// <summary>The classes that declare one of the lapse columns' constants, as a qualifier in front of it.</summary>
    private const string LapseQualifier = "(?:(?:IpRenewalPeriodWriter|IpRenewalRowColumns|IpRenewalRowIdCheck)\\.)?";

    /// <summary>Every write form of a lapse-date column in a file that deals with the renewal table, other than W3's.</summary>
    internal static List<string> OtherWriters(IReadOnlyDictionary<string, string> code) =>
        code.Select(f => (Path: f.Key.Replace('\\', '/'), f.Value))
            .Where(f => IsRenewalFile(f.Path, f.Value) && !f.Path.EndsWith(PeriodWriterFile, StringComparison.Ordinal)
                        && !NoRenewalWrite.Any(a => f.Path.EndsWith(a, StringComparison.Ordinal)))
            .SelectMany(f => LapseColumns
                .Where(c => WriteOf($"(?:\"{c.Key}\"|{LapseQualifier}{c.Value})").IsMatch(f.Value))
                .Select(c => $"{f.Path} writes {c.Key}"))
            .ToList();

    private static readonly Regex RenewalScope = new(
        @"sprk_iprenewal\b|IpRenewal(?:PeriodWriter|RowIdCheck)\.Table\b|IpRenewalPeriodWriter\.OfficeZoneColumn\b|IpRenewalDecisionRules\b|IpRenewalRowColumns\b|IpRenewalHistorySource\b", RegexOptions.CultureInvariant);

    /// <summary>The problems in <paramref name="code"/> (path → comment-free code): a file in scope naming the column outside
    /// <see cref="Allowed"/>, or a read-only file writing it.</summary>
    internal static List<string> Violations(IReadOnlyDictionary<string, string> code)
    {
        var problems = new List<string>();
        foreach (var (path, text) in code)
        {
            var relative = path.Replace('\\', '/');
            var inScope = relative.Contains("/Services/Ip/Renewals/", StringComparison.Ordinal) || RulesDataLibrary.IsSource(relative) || RenewalScope.IsMatch(text);
            if (!inScope || !Named.IsMatch(text))
                continue;

            var allowedKey = Allowed.Keys.FirstOrDefault(a => relative.EndsWith(a, StringComparison.Ordinal));
            if (allowedKey is null)
                problems.Add($"{relative} names the renewal's office zone column ({Column}); only W3, W5's reader, the classification and the registry may");
            else if (Allowed[allowedKey] == Use.ReaderOnly && Written.IsMatch(text))
                problems.Add($"{relative} writes the renewal's office zone column ({Column}); only W3 writes it");
        }

        return problems;
    }

    [Fact(DisplayName = "IP renewal 064h: the office zone column is named only by W3 (write and read), W5 (read), the classification and the registry")]
    public void TheColumnIsNamedOnlyWhereAllowed()
    {
        var code = SourceScan.ServerSourceFiles().ToDictionary(f => f, f => SourceScan.CodeText(File.ReadAllLines(f)), StringComparer.Ordinal);
        Assert.True(code.Count > 500, $"Only {code.Count} server files scanned; the scan is looking at the wrong folder.");

        var problems = Violations(code);
        Assert.True(problems.Count == 0, "Only W3 writes the renewal's office zone, and only W5 and the engine's row reader read it:\n  " + string.Join("\n  ", problems));

        foreach (var file in Allowed.Keys)
        {
            Assert.True(File.Exists(Path.Combine(SourceScan.RepoRoot, file)), $"{file} is allowed but does not exist (renamed? update Allowed)");
            Assert.True(code.Any(c => c.Key.Replace('\\', '/').EndsWith(file, StringComparison.Ordinal) && Named.IsMatch(c.Value)),
                $"{file} no longer names the column (update Allowed)");
        }
    }

    [Fact(DisplayName = "IP renewal 064h guard controls: a new file naming the column (each form) and W5 writing it fire; W3 writing, W5 reading, the Event's column and a comment do not")]
    public void Controls()
    {
        const string w3 = "src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalPeriodWriter.cs";
        const string w5 = "src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalDecisionWriter.cs";
        var problems = Violations(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/NewPath.cs"] = "row[\"sprk_officetimezone\"] = z;",
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Other.cs"] = "var t = \"sprk_iprenewal\"; body[\"sprk_officetimezone\"] = z;",
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Third.cs"] = "var t = IpRenewalPeriodWriter.Table; var c = IpRenewalPeriodWriter.OfficeZoneColumn;",
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Fourth.cs"] = "var c = IpRenewalPeriodWriter.OfficeZoneColumn;",
            // W5 writing: each write form.
            [w5] = "row[IpRenewalPeriodWriter.OfficeZoneColumn] = z;",
        });
        problems.AddRange(Violations(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [w5] = "row.Attributes.Add(IpRenewalPeriodWriter.OfficeZoneColumn, z);",
        }));
        problems.AddRange(Violations(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [w5] = "var d = new Entity(t) { [\"sprk_officetimezone\"] = \"x\" };",
        }));

        // uac-r2 F3: the collection-initializer pair, in each spelling; and SetAttributeValue.
        problems.AddRange(Violations(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [w5] = "var d = new Entity(t) { Attributes = { { OfficeZoneColumn, null } } };",
        }));
        problems.AddRange(Violations(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [w5] = "var d = new Entity(t) { Attributes = { { IpRenewalPeriodWriter.OfficeZoneColumn, z } } };",
        }));
        problems.AddRange(Violations(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [w5] = "var d = new Entity(t) { Attributes = {\n { \"sprk_name\", n },\n { \"sprk_officetimezone\", null },\n } };",
        }));
        problems.AddRange(Violations(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [w5] = "var a = new AttributeCollection { { \"sprk_officetimezone\", z } };",
        }));
        problems.AddRange(Violations(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [w5] = "row.SetAttributeValue(IpRenewalPeriodWriter.OfficeZoneColumn, z); row.SetAttributeValue<string>(OfficeZoneColumn, z);",
        }));

        Assert.Contains("src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/NewPath.cs names the renewal's office zone column (sprk_officetimezone); only W3, W5's reader, the classification and the registry may", problems);
        Assert.Contains("src/server/api/Sprk.Bff.Api/Services/Ip/Other.cs names the renewal's office zone column (sprk_officetimezone); only W3, W5's reader, the classification and the registry may", problems);
        Assert.Contains("src/server/api/Sprk.Bff.Api/Services/Ip/Third.cs names the renewal's office zone column (sprk_officetimezone); only W3, W5's reader, the classification and the registry may", problems);
        Assert.Contains($"{w5} writes the renewal's office zone column (sprk_officetimezone); only W3 writes it", problems);
        Assert.True(problems.Count(p => p == $"{w5} writes the renewal's office zone column (sprk_officetimezone); only W3 writes it") == 8, "each write form fires");
        Assert.Equal(12, problems.Count);

        // Must not fire: W3 writes and reads; W5 reads; the engine's Event column (no renewal in the file); a comment.
        Assert.Empty(Violations(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/IpRenewalRules.cs"] = "var d = new() { [\"sprk_officetimezone\"] = \"x\" };",
            [w3] = "row[OfficeZoneColumn] = z; var s = e.GetAttributeValue<string>(OfficeZoneColumn); var t = \"sprk_iprenewal\";"
                + " var d = new Entity(t) { Attributes = { { OfficeZoneColumn, z } } }; e.SetAttributeValue(OfficeZoneColumn, z);",
            [w5] = "var z = e.GetAttributeValue<string>(IpRenewalPeriodWriter.OfficeZoneColumn); var cols = new[] { IpRenewalPeriodWriter.OfficeZoneColumn };"
                + " var more = new[] { IpRenewalPeriodWriter.OfficeZoneColumn, \"sprk_name\" }; var q = new ColumnSet(IpRenewalPeriodWriter.OfficeZoneColumn, \"x\");",
            ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventColumns.cs"] = "internal const string OfficeTimeZone = \"sprk_officetimezone\"; e[\"sprk_officetimezone\"] = z;",
            ["src/server/api/Sprk.Bff.Api/Services/Ip/Renewals/Doc.cs"] = SourceScan.CodeText(["// row[\"sprk_officetimezone\"] = z; is W3's"]),
        }));
    }

    [Fact(DisplayName = "IP renewal 064h guard controls: a file of the library Spaarke.Rules.Data that names or writes the zone fires; its files as they are do not")]
    public void Controls_TheLibrary()
    {
        const string InLibrary = RulesDataLibrary.Folder + "NewReader.cs";
        var planted = new Dictionary<string, string>(StringComparer.Ordinal) { [InLibrary] = "row[\"sprk_officetimezone\"] = z;" };

        Assert.Equal([$"{InLibrary} names the renewal's office zone column (sprk_officetimezone); only W3, W5's reader, the classification and the registry may"], Violations(planted));
        Assert.Equal([$"{InLibrary} writes sprk_officetimezone"], OtherWriters(planted));

        var library = RulesDataLibrary.SourceFiles().ToDictionary(f => f, f => SourceScan.CodeText(File.ReadAllLines(f)), StringComparer.Ordinal);
        Assert.Contains(library.Keys, f => Path.GetFileName(f) == "IpRenewalHistorySource.cs");
        Assert.Empty(Violations(library));
        Assert.Empty(OtherWriters(library));
    }

    [Theory(DisplayName = "IP renewal 064h guard controls (rules-engine task 405b): the engine's row reader writing the zone fires; reading it does not")]
    [InlineData("row[IpRenewalPeriodWriter.OfficeZoneColumn] = z;", true)]
    [InlineData("row.SetAttributeValue(IpRenewalPeriodWriter.OfficeZoneColumn, z);", true)]
    [InlineData("var q = new ColumnSet(IpRenewalPeriodWriter.OfficeZoneColumn); var z = row.GetAttributeValue<string>(IpRenewalPeriodWriter.OfficeZoneColumn);", false)]
    public void TheEnginesRowReader_OnlyReadsTheColumn(string code, bool fires)
    {
        const string Reader = "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/IpRenewalRowReader.cs";

        var problems = Violations(new Dictionary<string, string>(StringComparer.Ordinal) { [Reader] = code });

        Assert.Equal(fires ? [$"{Reader} writes the renewal's office zone column (sprk_officetimezone); only W3 writes it"] : [], problems);
    }

    [Fact(DisplayName = "IP renewal 064c-4: only W3 writes a period's due date, grace end, office zone and number; the registry refuses each on every other path, by hand, import and mapping included")]
    public void OnlyW3WritesTheLapseDateColumns()
    {
        var code = SourceScan.ServerSourceFiles().ToDictionary(f => f, f => SourceScan.CodeText(File.ReadAllLines(f)), StringComparer.Ordinal);
        Assert.True(code.Count > 500, $"Only {code.Count} server files scanned; the scan is looking at the wrong folder.");
        Assert.True(OtherWriters(code) is { Count: 0 } none, "Only W3 writes these:\n  " + string.Join("\n  ", OtherWriters(code)));

        // The scan sees W3's own writes of all four, so it reads the write form in use.
        var w3 = code.Single(c => c.Key.Replace('\\', '/').EndsWith(PeriodWriterFile, StringComparison.Ordinal)).Value;
        Assert.Equal(LapseColumns.Keys.Select(c => $"Ip/Renewals/Copy.cs writes {c}").Order(StringComparer.Ordinal),
            OtherWriters(new Dictionary<string, string> { ["Ip/Renewals/Copy.cs"] = w3 + " IpRenewalPeriodWriter.Table" }).Order(StringComparer.Ordinal));

        // The routes that name columns as data: the create and update pipeline, the Update Record node, imports, and field mapping.
        var rule = RecordTableRules.All.Single(r => r.Table == "sprk_iprenewal");
        Assert.All(LapseColumns.Keys, column =>
        {
            Assert.Contains(column, rule.WriterOnlyColumns);
            Assert.Contains(column, rule.MappingProtectedColumns);
            Assert.True(IpRenewalRules.NotUserEditableColumns.ContainsKey(column), $"{column} is classified as not user-editable");
        });

        // By hand: secured, and locked on the form where it is on it (the zone is not).
        var secured = IpRenewalSettledColumnsFieldSecurityGuardTests.ExpectedColumns(
            File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", "common", "IpRenewalExpectedSecuredColumns.psd1")));
        Assert.All(LapseColumns.Keys, column => Assert.Contains($"sprk_iprenewal.{column}", secured));
        var form = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "src", "client", "webresources", "js", "sprk_ipright_form.js"));
        var locked = Regex.Match(form, @"RENEWAL_READ_ONLY\s*=\s*\[(?<c>[^\]]*)\]").Groups["c"].Value;
        Assert.All(LapseColumns.Keys.Where(c => c != Column), column => Assert.Contains($"\"{column}\"", locked));
    }

    [Theory(DisplayName = "IP renewal 064c-4 guard controls: another file writing a lapse-date column of the renewal fires; reading it, another table's column and a comment do not")]
    [InlineData("Ip/Renewals/IpRenewalDecisionWriter.cs", "row[IpRenewalPeriodWriter.DueDateColumn] = d;", true)]
    [InlineData("Ip/Renewals/NewPath.cs", "row[GraceEndColumn] = d;", true)]
    [InlineData("Ip/IpRenewalByHand.cs", "var t = \"sprk_iprenewal\"; row.SetAttributeValue(\"sprk_periodnumber\", 5);", true)]
    [InlineData("Import/NewImport.cs", "var e = new Entity(\"sprk_iprenewal\") { Attributes = { { \"sprk_officetimezone\", z } } };", true)]
    [InlineData("Ip/Other.cs", "row.Attributes.Add(IpRenewalPeriodWriter.PeriodColumn, 5);", true)]
    [InlineData("Ip/Other.cs", "row[IpRenewalRowColumns.PeriodColumn] = 5;", true)]
    [InlineData("Ip/Other.cs", "row.Attributes.Add(IpRenewalRowIdCheck.PeriodColumn, 5);", true)]
    [InlineData("Ip/Renewals/IpRenewalDecisionWriter.cs", "var d = e.GetAttributeValue<DateTime?>(IpRenewalPeriodWriter.DueDateColumn); var q = new ColumnSet(IpRenewalPeriodWriter.GraceEndColumn, \"x\");", false)]
    [InlineData("Office/OfficeService.cs", "payload[\"sprk_duedate\"] = due;", false)]
    [InlineData("Ip/Renewals/Doc.cs", "// row[DueDateColumn] = d; is W3's", false)]
    [InlineData("Ip/Renewals/Same.cs", "if (row[DueDateColumn] == d) return;", false)]
    public void OnlyW3WritesTheLapseDateColumns_Controls(string file, string source, bool fires) =>
        Assert.Equal(fires ? 1 : 0, OtherWriters(new Dictionary<string, string> { ["C:/r/src/server/api/Sprk.Bff.Api/Services/" + file] = SourceScan.CodeText([source]) }).Count);

    [Fact(DisplayName = "IP renewal 064h: the office zone column is writer-only and mapping-protected on sprk_iprenewal, and W3's engine columns hold it")]
    public void TheColumnIsWriterOnlyAndMappingProtected()
    {
        var rule = RecordTableRules.All.Single(r => r.Table == "sprk_iprenewal");

        Assert.Equal(Column, IpRenewalPeriodWriter.OfficeZoneColumn);
        Assert.Contains(Column, rule.WriterOnlyColumns);
        Assert.Contains(Column, rule.MappingProtectedColumns);
        Assert.Contains(Column, IpRenewalPeriodWriter.EngineColumns);
        Assert.True(IpRenewalRules.NotUserEditableColumns.ContainsKey(Column), "classified as not user-editable");
    }
}
