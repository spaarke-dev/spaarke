// specialist-legal-agents-contracts-r2 task 021 (FR-18) — NEGATIVE GUARD: the server has no tracked-change parser of its own beyond Compose's.
//
// THE RULE. A counterparty's tracked changes (w:ins / w:del) are read ONCE, by the contract engine's `markup_reader.py` (src/accelerators/core/engines), and reach
// the BFF as `markup.json` (the `markup-changes` schema). The BFF's redline summary reads that JSON; it must not grow a second reader of tracked changes in OpenXml.
// Compose already has one (DocxAnnotationReader and the content model, which author and re-author tracked changes in the user's own draft): that code is the
// BASELINE below. A new file that names a tracked-change element, an OpenXml tracked-change class or DocxAnnotationReader is a violation unless it is added to the
// baseline on purpose, in the same change, with a reason.
//
// WHAT IT SCANS. Every .cs file under src/server/** (the BFF and every library it shares; build output excluded), code only (comments are stripped, string
// literals are kept), for
//   D1  a tracked-change element name: w:ins, w:del, w:delText, w:moveFrom, w:moveTo, w:rPrChange, w:pPrChange (as it appears in XPath, an XName or an XML string);
//   D2  the string literal "ins" or "del" in a file that reads XML or OpenXml (an element local-name comparison);
//   D3  an OpenXml tracked-change class: InsertedRun, DeletedRun, DeletedText, MoveFromRun, MoveToRun;
//   D4  DocxAnnotationReader (the reader of w:ins / w:del / w:comment);
//   D5  the OpenXml paragraph-mark revision classes Inserted / Deleted (w:ins / w:del inside w:rPr) used as a type, in a file that uses OpenXml;
//   D6  an OpenXml property-change class: RunPropertiesChange, ParagraphPropertiesChange, SectionPropertiesChange, TablePropertiesChange, TableRowPropertiesChange,
//       TableCellPropertiesChange (formatting revisions: w:rPrChange, w:pPrChange, ...).
//
// HOW COMMENTS ARE STRIPPED (adversarial review F3). This guard does NOT use SourceScan.CodeText: that cuts a line at the first "//", even inside a string, so
// `doc.XPathSelectElements("//w:ins")` was invisible to it. StripComments below is string-aware (regular, verbatim, interpolated and raw strings, and char literals are
// kept whole; line and block comments are removed, newlines kept), and it is the ONE function both the real scan and every control use (Scan). SourceScan is unchanged.
//
// THE BASELINE IS A RATCHET. The listed files are the files that match today. A new matching file fails; a baseline entry that no longer exists or no longer
// matches also fails, so the list only shrinks. Enforced by this test (CLAUDE.md 16, the enforcement ladder: an ArchTest source-scan guard), not by prose.
//
// CONTROLS. Each detector has must-fire and must-not-fire snippets, run through the same Scan the real files go through; the file-level rule is exercised on synthetic files
// (outside the baseline: reported; inside it: not reported); and a non-vacuity test proves the scan reads the real source, including this task's own files, a file outside
// the BFF, and the Compose reader the baseline excludes.
//
// KEEP path: tests/Spaarke.ArchTests/** (ADR-038 Amendment A1): a structural fitness function.

using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

public sealed class NoTrackedChangeParserOutsideComposeGuardTests
{
    private const string BffRelativeRoot = "src/server/api/Sprk.Bff.Api";

    /// <summary>
    /// The files that match today (in code, not in comments; relative to the repository root, forward slashes). Compose authors and re-authors tracked changes in the user's own
    /// draft and reads them back for re-anchoring; none of it reads a counterparty's markup. A file is removed from this list when it stops matching.
    /// </summary>
    private static readonly string[] Baseline =
    [
        "src/server/api/Sprk.Bff.Api/Api/ComposeAnnotationEndpoints.cs",
        "src/server/api/Sprk.Bff.Api/Services/Compose/ComposeBlockMerge.cs",
        "src/server/api/Sprk.Bff.Api/Services/Compose/ComposeContentModelProjector.cs",
        "src/server/api/Sprk.Bff.Api/Services/Compose/ComposeDocumentRenderer.cs",
        "src/server/api/Sprk.Bff.Api/Services/Compose/ComposeDocxProjectionBuilder.cs",
        "src/server/api/Sprk.Bff.Api/Services/Compose/ComposeOoxmlPrimitives.cs",
        "src/server/api/Sprk.Bff.Api/Services/Compose/ComposeParaOffsetMapBuilder.cs",
        "src/server/api/Sprk.Bff.Api/Services/Compose/ComposeRunAuthor.cs",
        "src/server/api/Sprk.Bff.Api/Services/Compose/ComposeService.cs",
        "src/server/api/Sprk.Bff.Api/Services/Compose/ComposeShadowPatchEngine.cs",
        "src/server/api/Sprk.Bff.Api/Services/Compose/DocxAnnotationReader.cs",
    ];

    // ── Comment stripping: string-aware, the one used by the real scan and by every control ─────

    /// <summary>
    /// <paramref name="source"/> with its comments removed and everything else kept: line comments (<c>//</c>, <c>///</c>) and block comments are dropped (their newlines are kept), while a
    /// string literal (regular, verbatim <c>@"..."</c>, interpolated <c>$"..."</c> and raw <c>"""..."""</c>) and a char literal are copied whole, so a <c>//</c> or <c>/*</c> inside a string
    /// is text, not a comment. Approximate by design (this is a source scan, not a compiler): a quote nested inside an interpolation hole can end the literal early, which only
    /// affects where a later comment is cut, never what a string holds.
    /// </summary>
    internal static string StripComments(string source)
    {
        var result = new StringBuilder(source.Length);
        var i = 0;
        var n = source.Length;
        while (i < n)
        {
            var c = source[i];
            if (c == '/' && i + 1 < n && source[i + 1] == '/')
            {
                while (i < n && source[i] != '\n')
                {
                    i++;
                }

                continue;
            }

            if (c == '/' && i + 1 < n && source[i + 1] == '*')
            {
                i += 2;
                while (i < n && !(source[i] == '*' && i + 1 < n && source[i + 1] == '/'))
                {
                    if (source[i] == '\n')
                    {
                        result.Append('\n');
                    }

                    i++;
                }

                i = Math.Min(n, i + 2);
                result.Append(' ');
                continue;
            }

            if (c == '\'')
            {
                var end = CharLiteralEnd(source, i);
                result.Append(source, i, end - i);
                i = end;
                continue;
            }

            if (c is '"' or '$' or '@')
            {
                var end = StringLiteralEnd(source, i);
                if (end > i)
                {
                    result.Append(source, i, end - i);
                    i = end;
                    continue;
                }
            }

            result.Append(c);
            i++;
        }

        return result.ToString();
    }

    /// <summary>The index after the char literal that starts at <paramref name="start"/> (<c>'x'</c>, <c>'\''</c>, <c>'A'</c>), or after the quote alone when it is not one.</summary>
    private static int CharLiteralEnd(string s, int start)
    {
        var j = start + 1;
        if (j < s.Length && s[j] == '\\')
        {
            j += 2;
        }
        else
        {
            j += 1;
        }

        while (j < s.Length && j <= start + 10 && s[j] != '\'' && s[j] != '\n')
        {
            j++;
        }

        return j < s.Length && s[j] == '\'' ? j + 1 : start + 1;
    }

    /// <summary>The index after the string literal that starts at <paramref name="start"/> (with any <c>$</c> / <c>@</c> prefix), or <paramref name="start"/> when none starts there.</summary>
    private static int StringLiteralEnd(string s, int start)
    {
        var j = start;
        var verbatim = false;
        while (j < s.Length && (s[j] == '$' || s[j] == '@'))
        {
            verbatim |= s[j] == '@';
            j++;
        }

        if (j >= s.Length || s[j] != '"')
        {
            return start;
        }

        var quotes = 0;
        while (j + quotes < s.Length && s[j + quotes] == '"')
        {
            quotes++;
        }

        if (quotes >= 3)
        {
            // Raw string: ends at the next run of at least as many quotes.
            var k = j + quotes;
            while (k < s.Length)
            {
                if (s[k] == '"')
                {
                    var run = 0;
                    while (k + run < s.Length && s[k + run] == '"')
                    {
                        run++;
                    }

                    if (run >= quotes)
                    {
                        return k + run;
                    }

                    k += run;
                    continue;
                }

                k++;
            }

            return s.Length;
        }

        var p = j + 1;
        while (p < s.Length)
        {
            var ch = s[p];
            if (verbatim)
            {
                if (ch == '"')
                {
                    if (p + 1 < s.Length && s[p + 1] == '"')
                    {
                        p += 2;
                        continue;
                    }

                    return p + 1;
                }
            }
            else
            {
                if (ch == '\\')
                {
                    p += 2;
                    continue;
                }

                if (ch == '"')
                {
                    return p + 1;
                }

                if (ch == '\n')
                {
                    // An unterminated regular string ends at its line.
                    return p;
                }
            }

            p++;
        }

        return s.Length;
    }

    // ── The detectors, as pure functions over code text ─────────────────────────────────────────

    private static readonly Regex ElementName = new(
        @"\bw:(?:ins|del|delText|moveFrom|moveTo|rPrChange|pPrChange)\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex LocalNameLiteral = new("\"(?:ins|del)\"", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ReadsXml = new(@"DocumentFormat\.OpenXml|System\.Xml|\bXElement\b|\bXName\b|\bOpenXmlElement\b|\bXmlReader\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex UsesOpenXml = new(@"DocumentFormat\.OpenXml|\bOpenXmlElement\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TrackedChangeClass = new(@"\b(?:InsertedRun|DeletedRun|DeletedText|MoveFromRun|MoveToRun)\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex AnnotationReader = new(@"\bDocxAnnotationReader\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary><c>Inserted</c> / <c>Deleted</c> as a TYPE (a generic argument, <c>new</c>, <c>is</c>, <c>as</c>, <c>typeof</c>, a <c>Wordprocessing.</c> qualifier): never the bare words.</summary>
    private static readonly Regex ParagraphMarkRevision = new(
        @"(?:<\s*|\bnew\s+|\bis\s+|\bas\s+|\btypeof\s*\(\s*|\bWordprocessing\s*\.\s*)(?:Inserted|Deleted)\b",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex PropertyChangeClass = new(
        @"\b(?:RunPropertiesChange|ParagraphPropertiesChange|SectionPropertiesChange|TablePropertiesChange|TableRowPropertiesChange|TableCellPropertiesChange)\b",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The detectors that match <paramref name="code"/> (comments already stripped), by id.</summary>
    internal static IReadOnlyList<string> Findings(string code)
    {
        var found = new List<string>();
        if (ElementName.IsMatch(code))
        {
            found.Add("D1 tracked-change element name");
        }

        if (LocalNameLiteral.IsMatch(code) && ReadsXml.IsMatch(code))
        {
            found.Add("D2 \"ins\"/\"del\" element local name in XML code");
        }

        if (TrackedChangeClass.IsMatch(code))
        {
            found.Add("D3 OpenXml tracked-change class");
        }

        if (AnnotationReader.IsMatch(code))
        {
            found.Add("D4 DocxAnnotationReader");
        }

        if (ParagraphMarkRevision.IsMatch(code) && UsesOpenXml.IsMatch(code))
        {
            found.Add("D5 OpenXml paragraph-mark revision (Inserted/Deleted)");
        }

        if (PropertyChangeClass.IsMatch(code))
        {
            found.Add("D6 OpenXml property-change class");
        }

        return found;
    }

    /// <summary>
    /// The detectors that match <paramref name="source"/> as the file is written: comments stripped by <see cref="StripComments"/>, then <see cref="Findings"/>. The real scan and every
    /// control go through this one function, so a control cannot pass on text the real scan would never see.
    /// </summary>
    internal static IReadOnlyList<string> Scan(string source) => Findings(StripComments(source));

    /// <summary>The files (relative, forward slashes) of <paramref name="files"/> that match a detector and are not in <paramref name="baseline"/>, each with its findings.</summary>
    internal static IReadOnlyList<string> Violations(IEnumerable<(string RelativePath, string Source)> files, IReadOnlySet<string> baseline) =>
        files
            .Where(f => !baseline.Contains(f.RelativePath))
            .Select(f => (f.RelativePath, Found: Scan(f.Source)))
            .Where(f => f.Found.Count > 0)
            .Select(f => $"{f.RelativePath}: {string.Join(", ", f.Found)}")
            .ToList();

    private static string Normalise(string path) => path.Replace('\\', '/');

    /// <summary>Every server source file (relative path, raw text as written), build output excluded: <c>src/server/**</c>, the BFF and the libraries it shares.</summary>
    private static List<(string RelativePath, string Source)> ServerSources() =>
        SourceScan.ServerSourceFiles()
            .Select(f => (RelativePath: Normalise(SourceScan.Relative(f)), Source: File.ReadAllText(f)))
            .ToList();

    // ── The rule ───────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 021: no server file outside Compose's baseline reads tracked changes (w:ins/w:del, paragraph marks, formatting changes) or uses DocxAnnotationReader")]
    public void NoTrackedChangeParserOutsideCompose()
    {
        var violations = Violations(ServerSources(), Baseline.ToHashSet(StringComparer.Ordinal));

        Assert.True(
            violations.Count == 0,
            "A server file other than Compose's own reads tracked changes. A counterparty's markup is read by the contract engine (markup_reader.py) and reaches the BFF as "
            + "markup.json; the server must not parse w:ins/w:del itself. Use ContractRedlineMarkup over the staged markup.json, or add the file to this test's Baseline "
            + "on purpose, in the same change, with a reason. " + string.Join("; ", violations));
    }

    [Fact(DisplayName = "Task 021: the baseline is a ratchet: every entry exists and still matches a detector (a stale entry is removed)")]
    public void EveryBaselineEntryStillMatches()
    {
        var sources = ServerSources().ToDictionary(s => s.RelativePath, s => s.Source, StringComparer.Ordinal);

        var stale = Baseline.Where(entry => !sources.TryGetValue(entry, out var source) || Scan(source).Count == 0).ToList();

        Assert.True(stale.Count == 0, "Remove from the baseline: " + string.Join(", ", stale));
        Assert.Equal(Baseline.Length, Baseline.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact(DisplayName = "Task 021: the scan is not vacuous: it reads the real server source (BFF and libraries), this task's own files, and the Compose reader the baseline excludes")]
    public void TheScanReadsTheRealSource()
    {
        var sources = ServerSources().ToDictionary(s => s.RelativePath, s => s.Source, StringComparer.Ordinal);

        Assert.True(sources.Count > 500, $"the scan found only {sources.Count} server source files");
        Assert.Contains(sources.Keys, p => !p.StartsWith(BffRelativeRoot + "/", StringComparison.Ordinal));
        foreach (var own in new[]
                 {
                     "Services/Ai/ContractEngine/ContractRedlineMarkup.cs",
                     "Services/Ai/ContractEngine/ContractRedlineContinuation.cs",
                     "Services/Ai/PublicContracts/AgreementAi.RedlineSummary.cs",
                     "Services/Ai/PublicContracts/AgreementRedlineContracts.cs",
                     "Api/Mcp/LegalOperations/Agreements/SummarizeRedlineTool.cs",
                 })
        {
            var path = $"{BffRelativeRoot}/{own}";
            Assert.True(sources.TryGetValue(path, out var source), $"{path} was not scanned");
            Assert.Empty(Scan(source!));
        }

        var findings = Scan(sources[$"{BffRelativeRoot}/Services/Compose/DocxAnnotationReader.cs"]);
        Assert.Contains(findings, f => f.StartsWith("D1", StringComparison.Ordinal) || f.StartsWith("D3", StringComparison.Ordinal) || f.StartsWith("D4", StringComparison.Ordinal));
    }

    // ── Must-fire controls: each detector fires on the shape it claims, through the real Scan ───

    [Theory(DisplayName = "Task 021 (must-fire): each detector fires on its shape")]
    [InlineData("var ins = body.Descendants().Where(e => e.Name == W + \"ins\"); // x\nvar xml = \"<w:ins w:id=\\\"1\\\"/>\";", "D1")]
    [InlineData("var del = doc.XPathSelectElements(\"//w:del\");", "D1")]
    [InlineData("var ins = doc.XPathSelectElements(\"//w:ins\");", "D1")]
    [InlineData("var nodes = doc.SelectNodes(\".//w:ins | .//w:del\");", "D1")]
    [InlineData("var moved = doc.XPathSelectElements(\"/w:document/w:body//w:moveFrom\");", "D1")]
    [InlineData("var p = @\"//w:delText\";", "D1")]
    [InlineData("var url = \"https://example.test/a\"; var s = \"w:ins\";", "D1")]
    [InlineData("var open = \"/*\"; var s = \"w:ins\"; var close = \"*/\";", "D1")]
    [InlineData("var t = \"w:delText\";", "D1")]
    [InlineData("var m = \"w:moveFrom\";", "D1")]
    [InlineData("var f = doc.XPathSelectElements(\"//w:rPrChange\"); var g = \"w:pPrChange\";", "D1")]
    [InlineData("using System.Xml.Linq;\nvar e = el.Elements().Where(x => x.Name.LocalName == \"ins\");", "D2")]
    [InlineData("using DocumentFormat.OpenXml;\nif (element.LocalName == \"del\") { }", "D2")]
    [InlineData("foreach (var r in body.Descendants<InsertedRun>()) { }", "D3")]
    [InlineData("var d = paragraph.Elements<DeletedRun>();", "D3")]
    [InlineData("var t = run.GetFirstChild<DeletedText>();", "D3")]
    [InlineData("var moved = body.Descendants<MoveFromRun>();", "D3")]
    [InlineData("var reader = new DocxAnnotationReader();", "D4")]
    [InlineData("private static readonly DocxAnnotationReader Annotations = new();", "D4")]
    [InlineData("using DocumentFormat.OpenXml.Wordprocessing;\nforeach (var m in rPr.Elements<Inserted>()) { }", "D5")]
    [InlineData("using DocumentFormat.OpenXml.Wordprocessing;\nvar d = paragraph.ParagraphProperties?.ParagraphMarkRunProperties?.GetFirstChild<Deleted>();", "D5")]
    [InlineData("using DocumentFormat.OpenXml;\nif (element is Inserted mark) { }", "D5")]
    [InlineData("using DocumentFormat.OpenXml;\nvar t = typeof(Deleted);", "D5")]
    [InlineData("var x = new DocumentFormat.OpenXml.Wordprocessing.Inserted();", "D5")]
    [InlineData("var c = run.Descendants<RunPropertiesChange>();", "D6")]
    [InlineData("var c = paragraph.ParagraphProperties?.GetFirstChild<ParagraphPropertiesChange>();", "D6")]
    [InlineData("var c = table.Descendants<TableCellPropertiesChange>(); var s = new SectionPropertiesChange();", "D6")]
    public void EachDetectorFiresOnItsShape(string code, string detector)
    {
        Assert.Contains(Scan(code), f => f.StartsWith(detector, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 021 (must-fire): an XPath with a \"//\" in it is found by the scan the files go through, and reported as a file (adversarial review F3)")]
    public void AnXPathWithADoubleSlashIsNotCutAsAComment()
    {
        const string Code = "var ins = doc.XPathSelectElements(\"//w:ins\");";

        // SourceScan.CodeText cuts the line at its first "//", inside the string, so the element name would never have reached the detector; the scan keeps the string.
        Assert.Contains(Scan(Code), f => f.StartsWith("D1", StringComparison.Ordinal));
        Assert.Contains(Violations([($"{BffRelativeRoot}/Services/Other/XPathReader.cs", Code)], Baseline.ToHashSet(StringComparer.Ordinal)), v => v.Contains("D1", StringComparison.Ordinal));
    }

    // ── Must-not-fire controls: the sanctioned and the merely similar ───────────────────────────

    [Theory(DisplayName = "Task 021 (must-not-fire): code that reads the staged markup.json, or only looks similar, is not flagged")]
    [InlineData("var kind = change.GetProperty(\"kind\").GetString(); // insert, delete, replace, move, format")]
    [InlineData("const string Insert = \"insert\"; const string Delete = \"delete\";")]
    [InlineData("var field = \"w:instrText\"; var f = \"w:fldSimple\";")]
    [InlineData("var count = 0; var inserted = new List<int>(); var deleted = 1; var insertCount = 2;")]
    [InlineData("using System.Text.Json;\nvar x = \"ins\"; // no XML in this file")]
    [InlineData("var del = \"del\"; var unit = \"ins\"; // plain code, no xml")]
    [InlineData("var reader = new DocxAnnotationReaderOptions(); var other = new MyDocxAnnotationReader2();")]
    [InlineData("var revisions = new InsertedRunCount(); var run = new DeletedRunner();")]
    [InlineData("// w:ins and w:del are read by markup_reader.py\nvar ok = ContractRedlineMarkup.Read(data);")]
    [InlineData("/// <summary>Reads w:ins and w:del (the engine does).</summary>\nvar ok = 1;")]
    [InlineData("/* w:ins, w:del and DocxAnnotationReader, in a block comment\n   that runs over lines: Inserted, RunPropertiesChange */\nvar ok = 1;")]
    [InlineData("var url = \"https://example.test/a\"; // w:ins is read by the engine\nvar ok = 1;")]
    [InlineData("var s = \"a//b\"; /* w:del */ var ok = 1;")]
    [InlineData("var c = '/'; var d = '\"'; var ok = \"fine\"; // w:ins")]
    [InlineData("using DocumentFormat.OpenXml;\nvar deleted = item.IsDeleted; var s = Status.Deleted; var i = Status.Inserted; var l = new List<DeletedItem>();")]
    [InlineData("public enum Status { Inserted, Deleted }\nvar x = Status.Deleted;")]
    [InlineData("using DocumentFormat.OpenXml;\nvar name = nameof(Inserted); var propertyChanged = true; var pc = new PropertiesChangedEventArgs();")]
    [InlineData("var rows = list.Where(r => r.State == RowState.Deleted || r.State == RowState.Inserted);")]
    public void SimilarCodeIsNotFlagged(string code)
    {
        // The comment-stripping the real scan applies (StripComments, through Scan) is part of what is tested: a comment that names the elements is not a parser.
        Assert.Empty(Scan(code));
    }

    // ── The comment stripper itself ─────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Task 021: StripComments removes comments only, keeps every string and char literal whole, and keeps line structure")]
    [InlineData("a // b\nc", "a \nc")]
    [InlineData("a /* b\nc */ d", "a \n  d")]
    [InlineData("var s = \"//x\"; // y", "var s = \"//x\"; ")]
    [InlineData("var s = @\"//x \"\"/*\"\" y\"; // z", "var s = @\"//x \"\"/*\"\" y\"; ")]
    [InlineData("var s = $\"//{a}\"; // z", "var s = $\"//{a}\"; ")]
    [InlineData("var s = \"\"\"//raw \"x\" //\"\"\"; // z", "var s = \"\"\"//raw \"x\" //\"\"\"; ")]
    [InlineData("var c = '\"'; var s = \"//k\"; // z", "var c = '\"'; var s = \"//k\"; ")]
    [InlineData("var c = '\\''; var s = \"//k\"; // z", "var c = '\\''; var s = \"//k\"; ")]
    [InlineData("var s = \"a\\\"//b\"; // z", "var s = \"a\\\"//b\"; ")]
    public void StripCommentsIsStringAware(string source, string expected)
    {
        Assert.Equal(expected, StripComments(source));
    }

    // ── The rule on synthetic files ────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 021 (must-fire): a file outside the baseline that parses tracked changes is reported, naming the file and the detectors")]
    public void AFileOutsideTheBaselineIsReported()
    {
        var files = new List<(string, string)>
        {
            ($"{BffRelativeRoot}/Services/Ai/ContractEngine/ContractRedlineParser.cs", "var d = body.Descendants<InsertedRun>(); var s = \"w:del\";"),
            ($"{BffRelativeRoot}/Services/Other/Clean.cs", "var kind = \"insert\";"),
        };

        var violations = Violations(files, Baseline.ToHashSet(StringComparer.Ordinal));

        var single = Assert.Single(violations);
        Assert.StartsWith($"{BffRelativeRoot}/Services/Ai/ContractEngine/ContractRedlineParser.cs: ", single, StringComparison.Ordinal);
        Assert.Contains("D1", single, StringComparison.Ordinal);
        Assert.Contains("D3", single, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Task 021 (must-fire): a file in another server project is reported too (the scan covers src/server/**)")]
    public void AFileInAnotherServerProjectIsReported()
    {
        var files = new List<(string, string)> { ("src/server/shared/Spaarke.Core/Documents/RevisionReader.cs", "var c = run.Descendants<RunPropertiesChange>();") };

        var single = Assert.Single(Violations(files, Baseline.ToHashSet(StringComparer.Ordinal)));
        Assert.Contains("D6", single, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Task 021 (must-not-fire): a baseline file that matches is not reported; the same code anywhere else is")]
    public void ABaselineFileIsNotReported_ButTheSameCodeElsewhereIs()
    {
        const string Code = "var reader = new DocxAnnotationReader();";
        var inBaseline = ($"{BffRelativeRoot}/Services/Compose/ComposeService.cs", Code);
        var elsewhere = ($"{BffRelativeRoot}/Services/Compose/ANewComposeFile.cs", Code);

        Assert.Empty(Violations([inBaseline], Baseline.ToHashSet(StringComparer.Ordinal)));
        Assert.Single(Violations([elsewhere], Baseline.ToHashSet(StringComparer.Ordinal)));
    }
}
