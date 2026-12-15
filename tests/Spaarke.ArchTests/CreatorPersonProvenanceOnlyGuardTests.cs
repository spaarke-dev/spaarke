using System.Text.RegularExpressions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 037b (b3a; owner-approved column, uac-r2 condition c): <c>sprk_createdbyperson</c> on an IP right link records
/// who the link was made for and is PROVENANCE ONLY: no reader, filter or notice uses it for access.
/// <list type="bullet">
/// <item>The link table is in <see cref="RecordCreatorPerson.ProvenanceOnlyTables"/>, so <see cref="RecordCreatorPerson.IsTrustedForAccess"/>
/// is false for it, and true for every other stamped table (no other table changes).</item>
/// <item>The generic access readers (F3's move out of a secure record, the unfiled communication's creator, the people-targeting creator
/// term) ask <see cref="RecordCreatorPerson.IsTrustedForAccess"/>. <see cref="RecordCreatorPerson.IsStamped"/> is the WRITE question: its call
/// sites are exactly the stamping writers listed in <see cref="IsStampedCallers"/>; a new caller fails here until it is listed with a reason
/// (a writer) or asks <see cref="RecordCreatorPerson.IsTrustedForAccess"/> (a reader).</item>
/// <item>No server statement names the link table and the creator-person column together (a table-specific reader of a link's creator).</item>
/// <item>Every <c>IsStamped</c> TOKEN counts, not only a direct call: a method group (<c>.Where(RecordCreatorPerson.IsStamped)</c>), a
/// <c>Func</c> taken from it and a <c>nameof</c> are all uses. The two stamped-table sets (<see cref="RecordCreatorPerson.StampedTables"/>,
/// <see cref="RecordCreatorPerson.StampedChildTables"/>) are read only inside <c>RecordCreatorPerson.cs</c>, so the set cannot be asked directly
/// (<c>StampedChildTables.Contains(table)</c>) to get round <see cref="RecordCreatorPerson.IsTrustedForAccess"/>.</item>
/// </list>
/// Enforced by: these ArchTests (CI and the Stop hook). Must-fire: a synthetic unlisted <c>IsStamped</c> caller, a synthetic statement that
/// reads a link's creator person, the link table taken out of the provenance set, the method-group and <c>Func</c> forms of <c>IsStamped</c>, a
/// direct read of a stamped-table set in another file. Must-not-fire: the real source, a statement naming only one of the two, the existing
/// stamped tables, a comment or cref mention, and the definition file itself.
/// </summary>
public class CreatorPersonProvenanceOnlyGuardTests
{
    /// <summary>The files that use <see cref="RecordCreatorPerson.IsStamped"/> and how often: each use stamps or protects the column.</summary>
    internal static readonly IReadOnlyDictionary<string, (int Calls, string Reason)> IsStampedCallers = new Dictionary<string, (int, string)>(StringComparer.Ordinal)
    {
        ["RecordCreatorPerson.cs"] = (1, "IsTrustedForAccess: IsStamped and not provenance only"),
        ["RecordOwnershipResolver.cs"] = (2, "RecordOwnerResolution.StampCreatorOn (SDK row, Web API payload): the stamp"),
        ["RecordCreationService.cs"] = (2, "step 9's trace text, and the isolated create body's stamp"),
        ["DocumentCheckoutService.cs"] = (1, "the file version create's stamp"),
    };

    /// <summary>Any <c>IsStamped</c> token: a call, a method group, a <c>Func</c> assignment or a <c>nameof</c>.</summary>
    private static readonly Regex IsStampedToken = new(@"\bIsStamped\b", RegexOptions.Compiled);
    private static readonly Regex IsStampedDefinition = new(@"\bbool\s+IsStamped\s*\(", RegexOptions.Compiled);

    /// <summary>The two stamped-table sets; a read of either outside <see cref="SetOwnerFile"/> asks the set instead of IsTrustedForAccess.</summary>
    private static readonly Regex StampedSetToken = new(@"\bStamped(Child)?Tables\b", RegexOptions.Compiled);

    private static readonly Regex CrefAttribute = new(@"\bcref\s*=\s*""[^""]*""", RegexOptions.Compiled);

    /// <summary>The only server file that may name the stamped-table sets (the definition). No other src file reads them today.</summary>
    internal const string SetOwnerFile = "RecordCreatorPerson.cs";

    private static readonly Regex LinkTableToken = new(
        @"""sprk_iprightlink""|\bIpLinks\.LinkTable\b|\bIpWizardLinkWriter\.Table\b", RegexOptions.Compiled);

    private static readonly Regex CreatorColumnToken = new(
        @"(?<![a-z0-9])_?sprk_createdbyperson|\bRecordCreatorPerson\.(Column|ValueColumn|NavigationProperty)\b|\bRecordCreatorPersonColumn\.LogicalName\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// The lines with <c>/* */</c> and <c>//</c> (so <c>///</c>) comments and <c>cref</c> attributes removed. Strings are not parsed (as
    /// <see cref="SourceScan.StripLineComment"/>).
    /// </summary>
    internal static IEnumerable<string> CodeLines(IEnumerable<string> lines)
    {
        var inBlock = false;
        foreach (var raw in lines)
        {
            var line = raw;
            var code = new System.Text.StringBuilder();
            while (line.Length > 0)
            {
                if (inBlock)
                {
                    var end = line.IndexOf("*/", StringComparison.Ordinal);
                    if (end < 0) { line = string.Empty; break; }
                    inBlock = false;
                    line = line[(end + 2)..];
                    continue;
                }

                var block = line.IndexOf("/*", StringComparison.Ordinal);
                var lineComment = line.IndexOf("//", StringComparison.Ordinal);
                if (lineComment >= 0 && (block < 0 || lineComment < block))
                {
                    code.Append(line[..lineComment]);
                    line = string.Empty;
                }
                else if (block >= 0)
                {
                    code.Append(line[..block]);
                    line = line[(block + 2)..];
                    inBlock = true;
                }
                else
                {
                    code.Append(line);
                    line = string.Empty;
                }
            }

            yield return CrefAttribute.Replace(code.ToString(), string.Empty);
        }
    }

    /// <summary>The <c>IsStamped</c> token counts per file name that differ from <see cref="IsStampedCallers"/>. Empty when they agree.</summary>
    internal static List<string> IsStampedCallerProblems(IEnumerable<(string Path, string[] Lines)> files)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (path, lines) in files)
        {
            var calls = CodeLines(lines)
                .Sum(l => IsStampedToken.Matches(l).Count - IsStampedDefinition.Matches(l).Count);
            if (calls > 0)
                counts[Path.GetFileName(path)] = counts.GetValueOrDefault(Path.GetFileName(path)) + calls;
        }

        var problems = new List<string>();
        foreach (var file in counts.Keys.Union(IsStampedCallers.Keys).Order(StringComparer.Ordinal))
        {
            var found = counts.GetValueOrDefault(file);
            var expected = IsStampedCallers.TryGetValue(file, out var entry) ? entry.Calls : 0;
            if (found != expected)
            {
                problems.Add($"{file}: {found} RecordCreatorPerson.IsStamped use(s), expected {expected}. A reader that decides access asks "
                             + "RecordCreatorPerson.IsTrustedForAccess (a provenance-only table's creator person is never evidence), in any form "
                             + "(call, method group, Func); a new writer is listed in IsStampedCallers with its reason.");
            }
        }

        return problems;
    }

    /// <summary>Every code line outside <see cref="SetOwnerFile"/> that names <c>StampedTables</c> or <c>StampedChildTables</c>.</summary>
    internal static List<string> StampedSetReads(IEnumerable<(string Path, string[] Lines)> files)
    {
        var found = new List<string>();
        foreach (var (path, lines) in files.Where(f => Path.GetFileName(f.Path) != SetOwnerFile))
        {
            var n = 0;
            foreach (var code in CodeLines(lines))
            {
                n++;
                if (StampedSetToken.IsMatch(code))
                    found.Add($"{SourceScan.Relative(path)}:{n}: {code.Trim()}");
            }
        }

        return found;
    }

    /// <summary>Every statement that names the link table and the creator-person column together.</summary>
    internal static List<string> LinkCreatorReads(IEnumerable<(string Path, string[] Lines)> files)
    {
        var found = new List<string>();
        foreach (var (path, lines) in files)
        {
            foreach (var (statement, line) in SourceScan.Statements(lines))
            {
                if (LinkTableToken.IsMatch(statement) && CreatorColumnToken.IsMatch(statement))
                    found.Add($"{SourceScan.Relative(path)}:{line}: {statement.Trim()}");
            }
        }

        return found;
    }

    private static IEnumerable<(string Path, string[] Lines)> ServerFiles() =>
        SourceScan.ServerSourceFiles().Select(f => (f, SourceScan.ReadLines(f)));

    // ── The real source (must not fire) ─────────────────────────────────────────────────────────────

    [Fact(DisplayName = "037b b3a (c): the link's creator person is provenance only; every other stamped table is unchanged")]
    public void TheLinkTable_IsProvenanceOnly_AndNoOtherStampedTableIs()
    {
        Assert.Contains(IpLinks.LinkTable, RecordCreatorPerson.StampedChildTables);
        Assert.Equal([IpLinks.LinkTable], RecordCreatorPerson.ProvenanceOnlyTables.Order(StringComparer.Ordinal));
        Assert.True(RecordCreatorPerson.IsStamped(IpLinks.LinkTable), "the BFF stamps it (the c1-r1 census needs it)");
        Assert.False(RecordCreatorPerson.IsTrustedForAccess(IpLinks.LinkTable));
        Assert.False(RecordCreatorPerson.IsTrustedForAccess(IpLinks.LinkTable.ToUpperInvariant()));

        // Must not fire: every other stamped table, root or child, still decides access as before.
        foreach (var table in RecordCreatorPerson.StampedTables.Concat(RecordCreatorPerson.StampedChildTables).Where(t => t != IpLinks.LinkTable))
            Assert.True(RecordCreatorPerson.IsTrustedForAccess(table), table);
        Assert.False(RecordCreatorPerson.IsTrustedForAccess("sprk_notstamped"));
        Assert.False(RecordCreatorPerson.IsTrustedForAccess(null));
    }

    [Fact(DisplayName = "037b b3a (c): IsStamped is called only by the listed stamping writers; access readers ask IsTrustedForAccess")]
    public void IsStamped_IsCalledOnlyByTheListedWriters()
    {
        var problems = IsStampedCallerProblems(ServerFiles());

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact(DisplayName = "037b b3a (c): no server statement reads a link's creator person")]
    public void NoServerStatement_ReadsALinksCreatorPerson()
    {
        var reads = LinkCreatorReads(ServerFiles());

        Assert.True(reads.Count == 0, "sprk_createdbyperson on sprk_iprightlink is provenance only (uac-r2 condition c):"
                                      + Environment.NewLine + string.Join(Environment.NewLine, reads));
    }

    [Fact(DisplayName = "037b b3a (c): the stamped-table sets are named only in RecordCreatorPerson.cs; no reader asks the set directly")]
    public void StampedTableSets_AreReadOnlyInTheirDefinitionFile()
    {
        var reads = StampedSetReads(ServerFiles());

        Assert.True(reads.Count == 0, "StampedTables/StampedChildTables include the provenance-only link table; a reader that decides access asks "
                                      + "RecordCreatorPerson.IsTrustedForAccess, not the set (uac-r2 condition c):"
                                      + Environment.NewLine + string.Join(Environment.NewLine, reads));
    }

    // ── The guards bite (must fire) ─────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "037b b3a (c) must-fire: an unlisted IsStamped caller, or a listed file with one more call, is reported")]
    public void IsStampedGuard_FiresOnAnUnlistedCaller()
    {
        var real = ServerFiles().ToList();
        var reader = ("src/server/api/Sprk.Bff.Api/Services/Access/SomeAccessReader.cs", new[]
        {
            "var creator = RecordCreatorPerson.IsStamped(table) ? row.GetAttributeValue<EntityReference>(RecordCreatorPerson.Column)?.Id : null;",
        });

        var problems = IsStampedCallerProblems(real.Append(reader));
        Assert.Equal(["SomeAccessReader.cs"], problems.Select(p => p.Split(':')[0]));

        var resolver = real.Single(f => Path.GetFileName(f.Path) == "RecordOwnershipResolver.cs");
        var swapped = real.Where(f => f != resolver)
            .Append((resolver.Path, resolver.Lines.Append("var trusted = RecordCreatorPerson.IsStamped(request.EntityLogicalName);").ToArray()));
        Assert.Equal(["RecordOwnershipResolver.cs"], IsStampedCallerProblems(swapped).Select(p => p.Split(':')[0]));

        // Must not fire: the definition, a comment and IsTrustedForAccess are not calls.
        Assert.Empty(IsStampedCallerProblems(real.Append(("x/Other.cs", new[]
        {
            "public static bool IsStamped(string? t) => false;",
            "// RecordCreatorPerson.IsStamped(table) in a comment",
            "var ok = RecordCreatorPerson.IsTrustedForAccess(table);",
        }))).Where(p => p.StartsWith("Other.cs", StringComparison.Ordinal)));
    }

    [Fact(DisplayName = "037b b3a (c) must-fire: a statement naming the link table and the creator-person column is reported; one alone is not")]
    public void LinkCreatorGuard_FiresOnAStatementNamingBoth()
    {
        (string, string[])[] fire =
        [
            ("a.cs", ["var q = new QueryExpression(\"sprk_iprightlink\") { ColumnSet = new ColumnSet(RecordCreatorPerson.Column) };"]),
            ("b.cs", ["query.Criteria.AddCondition(RecordCreatorPerson.Column, ConditionOperator.Equal, caller); var t = IpLinks.LinkTable;"]),
            ("c.cs", ["var url = $\"{IpWizardLinkWriter.Table}?$select=_sprk_createdbyperson_value\";"]),
        ];
        Assert.Equal(3, LinkCreatorReads(fire).Count);

        (string, string[])[] quiet =
        [
            ("d.cs", ["var q = new QueryExpression(\"sprk_iprightlink\");"]),
            ("e.cs", ["var c = RecordCreatorPerson.Column;"]),
            ("f.cs", ["// \"sprk_iprightlink\" and RecordCreatorPerson.Column in a comment"]),
        ];
        Assert.Empty(LinkCreatorReads(quiet));
    }

    [Fact(DisplayName = "037b b3a (c) must-fire: IsStamped as a method group or a Func is reported; a comment, a cref and the definition are not")]
    public void IsStampedGuard_FiresOnTheMethodGroupAndFuncForms()
    {
        var real = ServerFiles().ToList();

        (string, string[])[] fire =
        [
            ("src/server/A.cs", ["var linked = tables.Where(RecordCreatorPerson.IsStamped).ToList();"]),
            ("src/server/B.cs", ["Func<string, bool> f = RecordCreatorPerson.IsStamped;"]),
            ("src/server/C.cs", ["var name = nameof(RecordCreatorPerson.IsStamped);"]),
        ];
        Assert.Equal(["A.cs", "B.cs", "C.cs"], IsStampedCallerProblems(real.Concat(fire)).Select(p => p.Split(':')[0]));

        // Must not fire: a line, doc, block or cref mention, and the definition.
        Assert.Empty(IsStampedCallerProblems(real.Append(("src/server/Quiet.cs", new[]
        {
            "// tables.Where(RecordCreatorPerson.IsStamped)",
            "/// <see cref=\"RecordCreatorPerson.IsStamped\"/> decides it",
            "/* Func<string, bool> f = RecordCreatorPerson.IsStamped;",
            "   still inside the block: RecordCreatorPerson.IsStamped */ var ok = 1;",
            "var r = Foo(/* cref=\"IsStamped\" */ 1);",
            "public static bool IsStamped(string? t) => false;",
        }))).Where(p => p.StartsWith("Quiet.cs", StringComparison.Ordinal)));
    }

    [Fact(DisplayName = "037b b3a (c) must-fire: a direct read of a stamped-table set outside RecordCreatorPerson.cs is reported; a comment, a cref and the definition file are not")]
    public void StampedSetGuard_FiresOnADirectSetRead()
    {
        (string, string[])[] fire =
        [
            ("src/server/api/Sprk.Bff.Api/Services/Access/SomeReader.cs", ["var ok = RecordCreatorPerson.StampedChildTables.Contains(x);"]),
            ("src/server/api/Sprk.Bff.Api/Services/Access/OtherReader.cs", ["foreach (var t in RecordCreatorPerson.StampedTables) { }"]),
        ];
        Assert.Equal(["SomeReader.cs", "OtherReader.cs"], StampedSetReads(fire).Select(r => Path.GetFileName(r.Split(':')[0])));

        (string, string[])[] quiet =
        [
            ("src/server/Comment.cs", ["// RecordCreatorPerson.StampedChildTables.Contains(x) is not a read", "/// <see cref=\"RecordCreatorPerson.StampedTables\"/>",
                "/* StampedTables */"]),
            ("src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordCreatorPerson.cs", ["public static readonly IReadOnlySet<string> StampedTables = new HashSet<string>();",
                "var both = StampedTables.Contains(t) || StampedChildTables.Contains(t);"]),
            ("src/server/Longer.cs", ["var x = MyStampedTablesCount + OtherStampedChildTablesList;"]),
        ];
        Assert.Empty(StampedSetReads(quiet));
    }
}
