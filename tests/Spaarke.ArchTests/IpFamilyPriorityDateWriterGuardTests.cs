using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 414c: nothing in <c>src/server</c> writes <c>sprk_earliestprioritydate</c>. On a family (<c>sprk_ipfamily</c>) the date is a
/// person's own entry, and it is part of the facts of every right in the family. A writer that works it out may count ordinary rights only: a restricted right's
/// date must not reach the family.
/// </summary>
/// <remarks>
/// <para>The family and the right have a column of this name, and code does not tell them apart reliably. So every statement that names the column is listed
/// (<see cref="Reads"/>), exactly: a new one fails, and so does an entry that is no longer there.</para>
/// <para><b>Limits.</b> The scan goes by the name in C# source. A name put together inside the word, and a value that a person's own form, request or import carries
/// through from data, are not seen. Who uses the library's list of family columns is held by <see cref="RulesDataLibrarySurfaceGuardTests"/>.</para>
/// <para><b>Maintenance.</b> A statement that reads: add it to <see cref="Reads"/> with what it does. A writer of the FAMILY's date goes to
/// uac-r2 (access) before it is built, leaves restricted rights out of the calculation, and gets a list of its own here with the test that proves that. A writer of a
/// RIGHT's own date only gets its line in that list, with the words that it is the right's.</para>
/// <para>Enforced by: this guard (CI and the Stop hook), with controls that fire and controls that do not.</para>
/// </remarks>
public sealed class IpFamilyPriorityDateWriterGuardTests
{
    /// <summary>The name in lower case as a column has it (whole, or the last part of a name put together), or with the prefix in any case.</summary>
    private static readonly Regex Column = new("earliestprioritydate|(?i:sprk_earliestprioritydate)", RegexOptions.CultureInvariant);

    private const string Rows = "src/server/shared/Spaarke.Rules.Data/IpFactRows.cs";

    /// <summary>File and the start of the statement → what it does. Each reads.</summary>
    internal static readonly IReadOnlyDictionary<(string File, string Start), string> Reads = new Dictionary<(string File, string Start), string>
    {
        [(Rows, "internal static readonly IReadOnlyList<string> FamilyColumns =")] = "the columns a family is read with",
        [(Rows, "internal static IpFactFamily FamilyOf(Entity e) =>")] = "takes the date from the row that was read, for the fact document",
    };

    /// <summary>Every statement of the files that names the column, with its white space made single.</summary>
    internal static List<(string File, string Statement)> Named(IEnumerable<(string File, string[] Lines)> files) =>
        files.SelectMany(f => SourceScan.Statements(f.Lines).Where(s => Column.IsMatch(s.Statement))
            .Select(s => (f.File, Regex.Replace(s.Statement, @"\s+", " ").Trim()))).ToList();

    private static List<string> Unlisted(IEnumerable<(string File, string Statement)> named) =>
        named.Where(n => !Reads.Keys.Any(k => k.File == n.File && n.Statement.StartsWith(k.Start, StringComparison.Ordinal)))
            .Select(n => $"{n.File}: {n.Statement}").ToList();

    [Fact(DisplayName = "414c: nothing in src/server writes the earliest priority date; every statement that names it is listed and reads")]
    public void NothingWritesTheEarliestPriorityDate()
    {
        var named = Named(SourceScan.ServerSourceFiles().Select(f => (SourceScan.Relative(f).Replace('\\', '/'), SourceScan.ReadLines(f))));

        var unlisted = Unlisted(named);
        Assert.True(unlisted.Count == 0, "A new use of sprk_earliestprioritydate (see Maintenance; a writer of the family's date goes to uac-r2 first):\n  " + string.Join("\n  ", unlisted));
        foreach (var read in Reads.Keys)
            Assert.Single(named, n => n.File == read.File && n.Statement.StartsWith(read.Start, StringComparison.Ordinal));
    }

    [Theory(DisplayName = "414c: control: a statement that sets the earliest priority date is found")]
    [InlineData("""family["sprk_earliestprioritydate"] = date;""")]
    [InlineData("""var changes = new Entity("sprk_ipfamily", id) { ["sprk_earliestprioritydate"] = date };""")]
    [InlineData("""private const string DateColumn = "sprk_earliestprioritydate";""")]
    [InlineData("""private const string DateColumn = "sprk_" + "earliestprioritydate";""")]
    [InlineData("""fields.Add("sprk_EarliestPriorityDate", date);""")]
    [InlineData("""var body = "{\"sprk_earliestprioritydate\":\"2026-01-01\"}";""")]
    public void Control_AWriterIsFound(string statement)
    {
        Assert.Single(Unlisted(Named([("src/server/api/Sprk.Bff.Api/Services/Ip/New.cs", ["class New", "{", "    void M() {", "        " + statement, "    }", "}"])])));
        Assert.NotEmpty(Unlisted(Named([(Rows, ["class New", "{", "    void M() {", "        " + statement, "    }", "}"])]))); // in the listed file too
    }

    [Theory(DisplayName = "414c: control: a comment and the name of the fact are not a use of the column")]
    [InlineData("// sets sprk_earliestprioritydate later")]
    [InlineData("""facts["earliestPriorityDate"] = Date(family.EarliestPriorityDate);""")]
    public void Control_NoUseOfTheColumn(string line) => Assert.Empty(Named([("src/server/New.cs", ["void M() {", line, "}"])]));
}
