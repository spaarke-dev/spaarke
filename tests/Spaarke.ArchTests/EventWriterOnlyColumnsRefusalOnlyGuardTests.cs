using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// uac-r2 condition iii on spaarke-data-onboarding-r1 task 015 step 4 (slice 4a): <c>RecordColumnSets.EventWriterOnlyColumns</c>,
/// the shared copy of the engine's writer-only stamps (<c>sprk_engineright</c> among them), is a REFUSAL set only. In
/// <c>src/server</c> it may be read only where a payload naming one of its columns is refused, never where a write list, a
/// mapping or an allow-list is built from it.
/// </summary>
/// <remarks>
/// <para><b>The allowed references, exactly.</b> Each allowed reference is pinned by file (repo-relative path equality) and by the
/// exact shape of its line (trimmed, line comments stripped), and each shape must occur exactly once:
/// <list type="bullet">
/// <item><c>RecordColumnSets.cs</c>: its declaration, and the event's row-1 policy (<c>R1TableColumnPolicies</c>), which
/// <c>ServerOwnedColumnRule</c> refuses a payload by.</item>
/// <item><c>RecordTableRules.cs</c>: the event rule's <c>WriterOnlyColumns</c>, which the BFF refuses a payload by.</item>
/// </list>
/// Any other reference fires: another file, another line shape in an allowed file (a <c>.Union(EventWriterOnlyColumns)</c>, a
/// <c>[.. EventWriterOnlyColumns]</c> spread into a write list), or a second copy of an allowed line. An identifier that merely
/// contains the name (<c>WritableEventWriterOnlyColumns</c>) counts as a reference too.</para>
/// <para><b>Armed.</b> The test also fails when an allowed reference disappears, so a renamed set cannot leave it guarding
/// nothing.</para>
/// <para>A comment naming the set is not a reference (<see cref="SourceScan.CodeText"/> strips line comments). Enforced by: this
/// ArchTest (CLAUDE.md §16 ladder: a source-scan guard, with must-fire and must-not-fire controls).</para>
/// </remarks>
public class EventWriterOnlyColumnsRefusalOnlyGuardTests
{
    private const string Name = "EventWriterOnlyColumns";

    private const string ColumnSetsFile = "src/server/shared/Spaarke.Dataverse/Invariants/RecordColumnSets.cs";

    private const string TableRulesFile = "src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordTableRules.cs";

    /// <summary>The only references allowed: (file, the line's exact trimmed shape). Each must occur exactly once.</summary>
    private static readonly (string File, string Line)[] Allowed =
    [
        (ColumnSetsFile, "public static readonly FrozenSet<string> EventWriterOnlyColumns = Of("),
        (ColumnSetsFile, "[\"sprk_event\"] = new(FrozenSet<string>.Empty, EventNumberColumn, EventWriterOnlyColumns),"),
        (TableRulesFile, "WriterOnlyColumns = RecordColumnSets.EventWriterOnlyColumns,"),
    ];

    private static readonly Lazy<(string Path, string Text)[]> Tree = new(() =>
        SourceScan.ServerSourceFiles().Select(f => (SourceScan.Relative(f).Replace('\\', '/'), SourceScan.ReadText(f))).ToArray());

    [Fact(DisplayName = "uac-r2 condition iii: RecordColumnSets.EventWriterOnlyColumns is read in src/server only by the reviewed refusal sites, each exactly once")]
    public void TheSharedWriterOnlySet_IsReadOnlyByTheRefusalSites()
    {
        var unexpected = Unexpected(Tree.Value);
        Assert.True(unexpected.Length == 0,
            "EventWriterOnlyColumns is a refusal set: it may be read only by its declaration, the event's row-1 policy and the event " +
            "rule's WriterOnlyColumns (uac-r2 condition iii). A write list, mapping or allow-list built from it would let a generic " +
            "writer set the engine's stamps. Found:\n" + string.Join("\n", unexpected));

        var missing = Missing(Tree.Value);
        Assert.True(missing.Length == 0, "the guard is armed: every allowed reference is found. Missing:\n" + string.Join("\n", missing));
    }

    [Fact(DisplayName = "uac-r2 condition iii controls: a reader in another file, a union or spread in an allowed file, a second copy of an allowed line fire; the current tree and a comment do not; a lost reference disarms")]
    public void TheGuard_MustFireAndMustNotFire()
    {
        // Must fire.
        var fire = new (string Name, (string Path, string Text)[] Files)[]
        {
            ("a new reader in another file", With("src/server/api/Sprk.Bff.Api/Services/Other/Reader.cs",
                "var stamps = RecordColumnSets.EventWriterOnlyColumns;\n")),
            ("the allowed shape in another file", With("src/server/api/Sprk.Bff.Api/Services/RecordCreation/OtherRules.cs",
                "            WriterOnlyColumns = RecordColumnSets.EventWriterOnlyColumns,\n")),
            (".Union in an allowed file", Appended(ColumnSetsFile,
                "    public static readonly FrozenSet<string> Writable = CommonServerOwnedColumns.Union(EventWriterOnlyColumns).ToFrozenSet();\n")),
            ("a spread into a write-list initializer in an allowed file", Appended(TableRulesFile,
                "            WritableColumns = Columns([.. RecordColumnSets.EventWriterOnlyColumns]),\n")),
            ("a multi-line spread whose own line is the bare reference", Appended(ColumnSetsFile,
                "    public static readonly FrozenSet<string> Writable = Of(\n        [.. EventWriterOnlyColumns]);\n")),
            ("a second copy of an allowed line", Appended(TableRulesFile,
                "            WriterOnlyColumns = RecordColumnSets.EventWriterOnlyColumns,\n")),
            ("an allowed line extended with a union", Replaced(TableRulesFile,
                "WriterOnlyColumns = RecordColumnSets.EventWriterOnlyColumns,",
                "WriterOnlyColumns = RecordColumnSets.EventWriterOnlyColumns.Union(Extra).ToFrozenSet(),")),
            ("an identifier containing the name", Appended(ColumnSetsFile,
                "    public static readonly FrozenSet<string> WritableEventWriterOnlyColumns = Of(\"sprk_runid\");\n")),
        };
        foreach (var (name, files) in fire)
            Assert.True(Unexpected(files).Length > 0, name + " must fire");

        // Must not fire: the current tree, and a comment naming the set.
        Assert.Empty(Unexpected(Tree.Value));
        Assert.Empty(Unexpected(With("src/server/api/Sprk.Bff.Api/Services/Other/Doc.cs",
            "/// <summary>Reads <c>RecordColumnSets.EventWriterOnlyColumns</c>.</summary>\n// EventWriterOnlyColumns\n")));

        // Armed: an allowed reference that disappears is reported.
        Assert.Empty(Missing(Tree.Value));
        Assert.NotEmpty(Missing(Replaced(ColumnSetsFile,
            "[\"sprk_event\"] = new(FrozenSet<string>.Empty, EventNumberColumn, EventWriterOnlyColumns),",
            "[\"sprk_event\"] = new(FrozenSet<string>.Empty, EventNumberColumn, FrozenSet<string>.Empty),")));
        Assert.NotEmpty(Missing(Replaced(TableRulesFile,
            "WriterOnlyColumns = RecordColumnSets.EventWriterOnlyColumns,", "WriterOnlyColumns = NoColumns,")));
    }

    /// <summary>Every reference that is not one allowed (file, line) occurrence: references in other files or of other shapes, and
    /// each copy of an allowed shape beyond the first.</summary>
    private static string[] Unexpected(IEnumerable<(string Path, string Text)> files)
    {
        var found = new List<string>();
        foreach (var (path, line, number) in References(files))
        {
            if (!Allowed.Contains((path, line)))
                found.Add($"{path}:{number}: {line}");
        }

        foreach (var group in References(files).GroupBy(r => (r.Path, r.Line)).Where(g => Allowed.Contains(g.Key) && g.Count() > 1))
            found.AddRange(group.Skip(1).Select(r => $"{r.Path}:{r.Number}: {r.Line} (a second copy of an allowed reference)"));

        return [.. found.Order(StringComparer.Ordinal)];
    }

    /// <summary>The allowed (file, line) references that are not found.</summary>
    private static string[] Missing(IEnumerable<(string Path, string Text)> files)
    {
        var found = References(files).Select(r => (r.Path, r.Line)).ToHashSet();
        return [.. Allowed.Where(a => !found.Contains(a)).Select(a => $"{a.File}: {a.Line}")];
    }

    /// <summary>Each occurrence of the name in code (line comments stripped): its file, its trimmed line and its line number.</summary>
    private static IEnumerable<(string Path, string Line, int Number)> References(IEnumerable<(string Path, string Text)> files)
    {
        foreach (var (path, text) in files)
        {
            if (!text.Contains(Name, StringComparison.Ordinal))
                continue;

            var lines = SourceScan.CodeText(text.Split('\n')).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var count = Regex.Matches(lines[i], Regex.Escape(Name)).Count;
                for (var n = 0; n < count; n++)
                    yield return (path.Replace('\\', '/'), lines[i].Trim(), i + 1);
            }
        }
    }

    private static (string Path, string Text)[] With(string path, string text) => [.. Tree.Value, (path, text)];

    private static (string Path, string Text)[] Appended(string path, string addition) =>
        [.. Tree.Value.Select(f => f.Path == path ? (f.Path, f.Text + "\n" + addition) : f)];

    private static (string Path, string Text)[] Replaced(string path, string from, string to) =>
        [.. Tree.Value.Select(f =>
        {
            if (f.Path != path)
                return f;
            Assert.Contains(from, f.Text); // the control edits a line the real file has
            return (f.Path, f.Text.Replace(from, to, StringComparison.Ordinal));
        })];
}
