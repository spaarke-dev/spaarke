using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// DI-189 (#3432): a consumer of <c>IFieldMappingDataverseService.RetrieveRecordFieldsAsync</c> reads a number in BOTH shapes the
/// reader boxes — a whole JSON number as <see cref="long"/>, any other as <see cref="double"/> — never in one alone.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> The reader once boxed every number as a double (its <c>TryGetInt64 ? l : GetDouble()</c> conditional was typed
/// double), and the callers that matched only <see cref="long"/> or <see cref="int"/> silently read "no value" on a real Dataverse:
/// the invoice-family person check denied everyone, the budget inquiry footer never named the record (DI-185). The reader now returns a
/// long for a whole number, so the reverse trap is just as real: a money, decimal or float column whose value happens to be whole
/// arrives as a long, and a consumer matching only <see cref="double"/> misses it. The value types themselves are pinned by
/// <c>RecordReadValueTypeTests</c> (Sprk.Bff.Api.Tests) over real Dataverse JSON.</para>
/// <para><b>Enforced by:</b> this source scan (CI and the Stop hook) over every <c>.cs</c> file under <c>src/server</c> that calls
/// <c>.RetrieveRecordFieldsAsync(</c>. In such a file, code (line comments removed) that matches a numeric TYPE — <c>is long</c>,
/// <c>case int</c>, a switch arm <c>double d =&gt;</c> / <c>long l when</c> / <c>int =&gt;</c> — is grouped into blocks (matches no more
/// than <see cref="BlockGap"/> lines apart: one switch, or a run of <c>if (x is …)</c> tests); every block must match both
/// <see cref="long"/> and <see cref="double"/>. A bare unbox of a row value (<c>(double)row["x"]</c>, <c>(long)row.GetValueOrDefault(…)</c>)
/// always fires: it throws on the other shape. So does an <c>as</c> cast to one numeric type (<c>row.GetValueOrDefault("x") as double?</c>):
/// it matches a single shape and reads "no value" (null) on the other, silently. Reading through text (<c>long.TryParse(raw.ToString(), …)</c>) or
/// <see cref="Convert"/> is not a type match and passes. Controls: planted one-type matches, unboxes and <c>as</c> casts fire; a two-shape switch, a
/// text parse, an <c>as string</c> / <c>as JsonElement?</c> cast and a comment do not.</para>
/// <para><b>Known limits.</b> Per block, not per value: a block that reads two columns could match long for one and double for the
/// other. Not covered: a value handed to another file before it is matched (the scan reads the calling file only), and a value
/// unboxed through a local (<c>row.TryGetValue("x", out var raw); (long)raw</c>), which the unbox pattern does not follow. There is no
/// allowlist: a calling file with a numeric match that is about something else (none today) is a false positive, and the fix is to
/// narrow the guard's patterns (with a must-not-fire control), never to exempt the file.</para>
/// </remarks>
public sealed class RecordReadNumericMatchGuardTests
{
    /// <summary>The largest line distance between two numeric type matches of one block.</summary>
    internal const int BlockGap = 8;

    private static readonly Regex Calls = new(@"\.RetrieveRecordFieldsAsync\s*\(", RegexOptions.CultureInvariant);

    /// <summary>A numeric type pattern: <c>is long</c>, <c>case double</c>, or a switch arm <c>int i =&gt;</c> / <c>long l when</c> / <c>double =&gt;</c>.</summary>
    private static readonly Regex TypeMatch = new(
        @"\b(?:is|case)\s+(?:not\s+)?(?<type>long|int|short|double|float|decimal)\b(?!\s*\.)"
        + @"|(?:^|[{,])[ \t]*(?<type>long|int|short|double|float|decimal)(?:\s+[A-Za-z_]\w*)?\s*(?:=>|\bwhen\b)",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>A bare unbox of a row value: <c>(double)row["x"]</c>, <c>(long)row.GetValueOrDefault(…)</c>.</summary>
    private static readonly Regex Unbox = new(
        @"\(\s*(?:long|int|short|double|float|decimal)\??\s*\)\s*[A-Za-z_][\w.]*\s*(?:\[|\.GetValueOrDefault\s*\()",
        RegexOptions.CultureInvariant);

    /// <summary>An <c>as</c> cast to one numeric type: <c>row.GetValueOrDefault("x") as double?</c>. Null on the other shape.</summary>
    private static readonly Regex NumericAs = new(
        @"\bas\s+(?:long|int|short|double|float|decimal)\b\??",
        RegexOptions.CultureInvariant);

    /// <summary>Every one-shape numeric read in <paramref name="lines"/>, as "line N: reason".</summary>
    internal static IReadOnlyList<string> Violations(IReadOnlyList<string> lines)
    {
        var code = SourceScan.CodeText(lines);
        var problems = new List<string>();

        foreach (Match unbox in Unbox.Matches(code))
        {
            problems.Add($"line {SourceScan.LineOf(code, unbox.Index)}: '{unbox.Value.Trim()}' unboxes one numeric type; the reader "
                + "returns a long for a whole number and a double otherwise, so this throws on the other");
        }

        foreach (Match cast in NumericAs.Matches(code))
        {
            problems.Add($"line {SourceScan.LineOf(code, cast.Index)}: '{cast.Value.Trim()}' casts to one numeric type; the reader "
                + "returns a long for a whole number and a double otherwise, so this reads null (\"no value\") on the other");
        }

        var matches = TypeMatch.Matches(code)
            .Select(m => (Line: SourceScan.LineOf(code, m.Index), Type: m.Groups["type"].Value))
            .OrderBy(m => m.Line)
            .ToList();

        var block = new List<(int Line, string Type)>();
        void Close()
        {
            if (block.Count == 0)
                return;
            var types = block.Select(b => b.Type).ToHashSet(StringComparer.Ordinal);
            if (!types.Contains("long") || !types.Contains("double"))
            {
                problems.Add($"lines {block[0].Line}-{block[^1].Line}: matches {string.Join("/", types.Order(StringComparer.Ordinal))} but not "
                    + $"{(types.Contains("long") ? "double" : "long")}; the reader returns a long for a whole number and a double otherwise "
                    + "(a choice, a whole number, or a money value that happens to be whole, is a long)");
            }

            block.Clear();
        }

        foreach (var match in matches)
        {
            if (block.Count > 0 && match.Line - block[^1].Line > BlockGap)
                Close();
            block.Add(match);
        }

        Close();
        return problems;
    }

    [Fact(DisplayName = "DI-189 (#3432): every RetrieveRecordFieldsAsync consumer in src/server reads a number as both a long and a double")]
    public void EveryRecordReadConsumer_ReadsBothNumericShapes()
    {
        var callers = SourceScan.ServerSourceFiles()
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Spaarke.Dataverse{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (File: SourceScan.Relative(f).Replace('\\', '/'), Lines: SourceScan.ReadLines(f)))
            .Where(f => Calls.IsMatch(SourceScan.CodeText(f.Lines)))
            .ToList();
        Assert.True(callers.Count >= 6, $"Only {callers.Count} RetrieveRecordFieldsAsync callers were found; the guard would be vacuous.");

        // The scan sees the real two-shape readers (not vacuous on the files that matter).
        var invoiceFamily = callers.Single(c => c.File.EndsWith("/Services/Dataverse/InvoiceFamilyLockedWrite.cs", StringComparison.Ordinal));
        Assert.Contains(TypeMatch.Matches(SourceScan.CodeText(invoiceFamily.Lines)), m => m.Groups["type"].Value == "double");

        var problems = callers
            .SelectMany(c => Violations(c.Lines).Select(v => $"{c.File} {v}"))
            .ToList();

        Assert.True(problems.Count == 0,
            "A consumer of RetrieveRecordFieldsAsync reads a number in one shape only. Match long AND double (and int if you like), or "
            + "read through Convert.ToInt64 / Convert.ToDecimal on IConvertible:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Theory(DisplayName = "DI-189: the guard fires on a one-shape numeric read (must-fire control)")]
    [InlineData("var mode = row[\"accessmode\"] is long l ? l : (long?)null;")]
    [InlineData("var amount = row[\"sprk_totalamount\"] is double d ? (decimal)d : 0m;")]
    [InlineData("var standard = value switch\n{\n    int i => i == 1,\n    long l => l == 1,\n    _ => false,\n};")]
    [InlineData("var money = value switch\n{\n    decimal m => m,\n    double d => (decimal)d,\n    _ => 0m,\n};")]
    [InlineData("switch (value)\n{\n    case long whole:\n        return whole;\n}")]
    [InlineData("var version = (long)row[\"versionnumber\"]!;")]
    [InlineData("var amount = (double)row.GetValueOrDefault(\"sprk_totalamount\");")]
    [InlineData("if (value is not long) return null;")]
    [InlineData("var b = row[\"x\"] as double?;")]
    [InlineData("var c = row.GetValueOrDefault(\"sprk_totalamount\") as long?;")]
    [InlineData("var d = value as decimal?;")]
    [InlineData("var standard = value switch { int i => i == 1, long l => l == 1, _ => false };")]
    public void TheGuard_FiresOnAOneShapeRead(string planted)
    {
        Assert.NotEmpty(Violations(Fixture(planted)));
    }

    [Theory(DisplayName = "DI-189: the guard stays quiet on a two-shape read, a text parse, a Convert, a comment and a numeric conversion (must-not-fire control)")]
    [InlineData("var mode = value switch\n{\n    long l => l,\n    int i => i,\n    double d when d == Math.Floor(d) => (long)d,\n    _ => (long?)null,\n};")]
    [InlineData("var money = value switch\n{\n    decimal d => d,\n    double d => (decimal)d,\n    long l => l,\n    int i => i,\n    _ => (decimal?)null,\n};")]
    [InlineData("if (value is double d) return (decimal)d;\nif (value is int i) return i;\nif (value is long l) return l;")]
    [InlineData("var ok = long.TryParse(raw.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version);")]
    [InlineData("var amount = Convert.ToDecimal(row[\"sprk_totalamount\"], CultureInfo.InvariantCulture);")]
    [InlineData("// row[\"accessmode\"] is long l was the bug")]
    [InlineData("var total = (decimal)amount + (long)count;")]
    [InlineData("static int? TryReadInt(Dictionary<string, object?> row, string column) => null;")]
    [InlineData("Func<long, bool> f = (long l) => l > 0;")]
    [InlineData("var inRange = whole is >= int.MinValue and <= int.MaxValue;")]
    [InlineData("internal static long Version => 1;")]
    [InlineData("var s = row[\"x\"] as string;")]
    [InlineData("var e = row[\"x\"] as JsonElement?;")]
    [InlineData("var g = row.GetValueOrDefault(\"x\") as Guid?;")]
    [InlineData("var i = row[\"x\"] as IntentRecord;")]
    public void TheGuard_StaysQuiet_OnATwoShapeRead(string planted)
    {
        Assert.Empty(Violations(Fixture(planted)));
    }

    [Fact(DisplayName = "DI-189: two one-shape blocks far apart are judged separately (a long-only block is not excused by a double elsewhere)")]
    public void Blocks_AreJudgedSeparately()
    {
        var planted = "var a = row[\"x\"] is long l ? l : 0;" + string.Concat(Enumerable.Repeat("\n", BlockGap + 2))
            + "var b = row[\"y\"] is double d ? d : 0;";

        Assert.Equal(2, Violations(Fixture(planted)).Count);
    }

    private static string[] Fixture(string planted) =>
        ["namespace Fixture;", "internal static class Planted", "{", "    internal static object? Read(Dictionary<string, object?> row, object? value)", "    {",
            .. planted.Split('\n').Select(l => "        " + l), "    }", "}"];
}
