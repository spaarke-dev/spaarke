using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405ah (D2): the text of a renewal period's member key stands in one class, <c>CycleMemberKeys</c>. A period has two forms of it, with a mark
/// and without, so code that writes or cuts the text itself would know one of them only.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>No other server code has the literal (<see cref="LiteralsIn"/>): a string that starts with the prefix, or the prefix with a value, a number, a mark or a pattern
/// right behind it.</item>
/// <item>The constant of the prefix is used by the server's reader on top of the class alone (<see cref="PrefixUsers"/>); every other place calls a method.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire controls (each way to write the literal, the constant in another file) and must-not-fire controls
/// (a comment, a sentence, a named argument, the real tree).
/// </remarks>
public sealed class PeriodKeyLiteralGuardTests
{
    private const string Owner = "src/server/shared/Spaarke.Rules/Evaluation/Cycles/CycleMemberKeys.cs";
    private const string Reader = "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/RenewalTaskMember.cs";
    private const string Use = "Write the key with CycleMemberKeys.Of and read it with CycleMemberKeys.Read or RenewalTaskMember (task 405ah):\n";

    private static readonly string[] PrefixUsers = [Owner, Reader];

    [Fact(DisplayName = "405ah: the text of a renewal period's member key stands in CycleMemberKeys alone")]
    public void TheLiteral_StandsInOneClass()
    {
        var files = Files();
        var found = files.Where(f => f.File != Owner).SelectMany(f => LiteralsIn(f.File, f.Code)).ToList();

        Assert.True(found.Count == 0, Use + string.Join("\n", found));
        Assert.Single(LiteralsIn(Owner, files.Single(f => f.File == Owner).Code)); // the scan sees it where it is
    }

    [Fact(DisplayName = "405ah: the constant of the prefix is used by CycleMemberKeys and RenewalTaskMember alone")]
    public void ThePrefix_IsUsedByTheReadersAlone()
    {
        var users = Files().Where(f => UsesPrefix(f.Code)).Select(f => f.File).Order(StringComparer.Ordinal).ToList();

        Assert.True(users.SequenceEqual(PrefixUsers.Order(StringComparer.Ordinal)), Use + string.Join("\n", users));
    }

    // ── the check itself ──

    [Theory(DisplayName = "405ah control: each way to write the literal fires")]
    [InlineData("const string Prefix = \"period:\";")]
    [InlineData("var key = \"period:\" + number;")]
    [InlineData("var key = $\"period:{period}/{part}\";")]
    [InlineData("var key = $\"{group}/period:{period}\";")]
    [InlineData("memberKey.StartsWith(\"period:3\")")]
    [InlineData("query.AddCondition(column, ConditionOperator.Like, \"period:%\");")]
    [InlineData("var key = \"x/period:3~\" + mark;")]
    [InlineData("var key = @\"period:\" + number;")]
    [InlineData("new Regex(\"^period:[0-9]+\")")]
    [InlineData("new Regex(\"^period:\\\\d+\")")]
    [InlineData("var key = \"period:\" + number; // the key")]
    public void Control_TheLiteral(string code) => Assert.Single(LiteralsIn("New.cs", SourceScan.CodeText([code])));

    [Theory(DisplayName = "405ah control: a comment, a sentence, a named argument and another word do not fire")]
    [InlineData("/// <summary>The key <c>period:{n}/due</c>.</summary>")]
    [InlineData("Of(period, part); // period:3/due")]
    [InlineData("\"The renewal of this period: pay it, or give an instruction.\"")]
    [InlineData("\"Close period: paid by another channel\"")]
    [InlineData("$\"For this period: {count} open Tasks\"")]
    [InlineData("_world.Make(period: 3)")]
    [InlineData("var key = \"graceperiod:3\";")]
    [InlineData("CycleMemberKeys.Of(period, CycleMemberKeys.DuePart)")]
    public void Control_NotTheLiteral(string code) => Assert.Empty(LiteralsIn("New.cs", SourceScan.CodeText([code])));

    [Fact(DisplayName = "405ah control: the constant of the prefix fires in code and not in a comment or as part of another name")]
    public void Control_ThePrefix()
    {
        Assert.True(UsesPrefix(SourceScan.CodeText(["key.StartsWith(CycleMemberKeys.PeriodPrefix, StringComparison.Ordinal)"])));
        Assert.True(UsesPrefix(SourceScan.CodeText(["using static Spaarke.Rules.Evaluation.Cycles.CycleMemberKeys;", "key.StartsWith(PeriodPrefix)"])));
        Assert.False(UsesPrefix(SourceScan.CodeText(["// CycleMemberKeys.PeriodPrefix", "var x = AccountingPeriodPrefix;"])));
    }

    // ── the scan ──

    private static List<(string File, string Code)> Files()
    {
        var files = SourceScan.ServerSourceFiles().Select(f => (File: SourceScan.Relative(f).Replace('\\', '/'), Path: f))
            .Where(f => SourceScan.ReadText(f.Path) is var text && (text.Contains("period:", StringComparison.Ordinal) || text.Contains("PeriodPrefix", StringComparison.Ordinal)))
            .Select(f => (f.File, SourceScan.CodeText(SourceScan.ReadLines(f.Path)))).ToList();
        Assert.Contains(files, f => f.File == Owner);
        return files;
    }

    /// <summary>Where <paramref name="code"/> has the literal: right after an opening quote, or anywhere with something other than a space or a word behind it.</summary>
    private static IReadOnlyList<string> LiteralsIn(string file, string code) =>
        Regex.Matches(code, @"""period:|\bperiod:(?=[0-9{%~""\[\\(])", RegexOptions.CultureInvariant)
            .Select(m => file + ":" + SourceScan.LineOf(code, m.Index) + " has the text of a period's key").ToList();

    private static bool UsesPrefix(string code) => Regex.IsMatch(code, @"\bPeriodPrefix\b", RegexOptions.CultureInvariant);
}
