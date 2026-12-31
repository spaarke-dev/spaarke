using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Text.RegularExpressions;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.RecordCreation;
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
/// <item><c>RecordColumnSets.cs</c>: its declaration; the event's row-1 policy (<c>R1TableColumnPolicies</c>), which
/// <c>ServerOwnedColumnRule</c> refuses a payload by; and <c>NeverDerivedColumns</c> (uac-r2 pass 2 condition a), which the
/// registry refuses a derived key by.</item>
/// <item><c>RecordTableRules.cs</c>: the event rule's <c>WriterOnlyColumns</c>, which the BFF refuses a payload by.</item>
/// </list>
/// Any other reference fires: another file, another line shape in an allowed file (a <c>.Union(EventWriterOnlyColumns)</c>, a
/// <c>[.. EventWriterOnlyColumns]</c> spread into a write list), or a second copy of an allowed line. An identifier that merely
/// contains the name (<c>WritableEventWriterOnlyColumns</c>) counts as a reference too.</para>
/// <para><b>Armed.</b> The test also fails when an allowed reference disappears, so a renamed set cannot leave it guarding
/// nothing.</para>
/// <para>A comment naming the set is not a reference: <see cref="CodeText"/> strips line comments, but only a <c>//</c> that is
/// outside a string or char literal (uac-r2 pass 2, bypass i: <see cref="SourceScan.CodeText"/> cuts a line at the first
/// <c>//</c>, so <c>"https://x" + RecordColumnSets.EventWriterOnlyColumns…</c> hid the reference).</para>
/// <para><b>Backed by an IL scan (uac-r2 pass 2, bypasses i and ii).</b> The text scan matches a NAME; the compiled code says
/// what is actually read, whatever the source spelled. Over the production assemblies (<see cref="ProductionAssemblies"/>: the
/// BFF, the onboarding job and their <c>Spaarke.</c> / <c>Sprk.</c> referenced-assembly closure, pinned by name; uac-r2 pass 3 added
/// <c>Spaarke.Scheduling</c>), with <see cref="IlCallScan"/>'s decoder,
/// four pins hold, each exactly
/// (a new reader fails, and so does a pinned one that stops reading, so the pin cannot go stale):
/// <list type="number">
/// <item>Every load of the field <c>RecordColumnSets.EventWriterOnlyColumns</c> (<c>ldsfld</c>, <c>ldsflda</c>, or an
/// <c>ldtoken</c> of it; the declaration's own <c>stsfld</c> is not a read) is in <see cref="EventSetReaders"/>: the two static
/// initializers that build refusal sets from it.</item>
/// <item>Every load of <c>RecordColumnSets.R1TableColumnPolicies</c>, the other way to the set
/// (<c>R1TableColumnPolicies["sprk_event"].WriterOnlyColumns</c>, bypass ii), is in <see cref="PolicyMapReaders"/>.</item>
/// <item>Every call of a <c>WriterOnlyColumns</c> getter, on <see cref="TableColumnPolicy"/> or on
/// <see cref="RecordTableRule"/> (whose event rule holds the same set instance), is in <see cref="WriterOnlyGetterCallers"/>:
/// the refusal code of <c>ServerOwnedColumnRule</c>, <c>RecordCreationService</c> and <c>RecordTableRules</c>, and the
/// reviewed readers listed there with their reasons.</item>
/// <item>Every load or store of <c>RecordColumnSets.NeverDerivedColumns</c> (internal; a copy of every engine stamp, uac-r2
/// pass 3) is in <see cref="NeverDerivedAccessors"/>: <c>RecordInvariantRegistry.DerivedKeyRefusal</c>, its one reader, and
/// the static initializer that stores it.</item>
/// </list>
/// Pin 3 is what closes bypass ii: a policy or a rule handed out by an allowed reader still cannot have its writer-only set read
/// anywhere new. Pin 2 narrows who may hold a policy at all. A pin is a METHOD, matched by its type's full name and its source
/// method's name (a lambda is not its enclosing method: <see cref="IlCallScan.SourceMethodName"/>).</para>
/// <para><b>Not covered.</b> A read chosen at run time (reflection by name, a late binder, an <c>[UnsafeAccessor]</c>), an
/// assembly this project does not load, and a copy of the set's MEMBERS taken by an allowed reader and handed on (the allowed
/// readers build refusal sets only, which their own tests pin). Enforced by: this ArchTest (CLAUDE.md §16 ladder: a
/// source-scan and an IL-scan guard, with must-fire and must-not-fire controls).</para>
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
        (ColumnSetsFile, "[\"sprk_event\"] = new(MonitoringFlagOnly, EventNumberColumn, Of([.. EventWriterOnlyColumns, MonitoringFlagColumn])),"),
        (ColumnSetsFile, "internal static readonly FrozenSet<string> NeverDerivedColumns = Of([.. CommonServerOwnedColumns, \"sprk_securitybu\", \"statecode\", .. EventWriterOnlyColumns]);"),
        (TableRulesFile, "WriterOnlyColumns = Columns([.. RecordColumnSets.EventWriterOnlyColumns, RecordColumnSets.MonitoringFlagColumn]),"),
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
                "            WriterOnlyColumns = Columns([.. RecordColumnSets.EventWriterOnlyColumns, RecordColumnSets.MonitoringFlagColumn]),\n")),
            (".Union in an allowed file", Appended(ColumnSetsFile,
                "    public static readonly FrozenSet<string> Writable = CommonServerOwnedColumns.Union(EventWriterOnlyColumns).ToFrozenSet();\n")),
            ("a spread into a write-list initializer in an allowed file", Appended(TableRulesFile,
                "            WritableColumns = Columns([.. RecordColumnSets.EventWriterOnlyColumns]),\n")),
            ("a multi-line spread whose own line is the bare reference", Appended(ColumnSetsFile,
                "    public static readonly FrozenSet<string> Writable = Of(\n        [.. EventWriterOnlyColumns]);\n")),
            ("a second copy of an allowed line", Appended(TableRulesFile,
                "            WriterOnlyColumns = Columns([.. RecordColumnSets.EventWriterOnlyColumns, RecordColumnSets.MonitoringFlagColumn]),\n")),
            ("an allowed line extended with a union", Replaced(TableRulesFile,
                "WriterOnlyColumns = Columns([.. RecordColumnSets.EventWriterOnlyColumns, RecordColumnSets.MonitoringFlagColumn]),",
                "WriterOnlyColumns = Columns([.. RecordColumnSets.EventWriterOnlyColumns, RecordColumnSets.MonitoringFlagColumn, Extra]),")),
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
            "[\"sprk_event\"] = new(MonitoringFlagOnly, EventNumberColumn, Of([.. EventWriterOnlyColumns, MonitoringFlagColumn])),",
            "[\"sprk_event\"] = new(FrozenSet<string>.Empty, EventNumberColumn, FrozenSet<string>.Empty),")));
        Assert.NotEmpty(Missing(Replaced(TableRulesFile,
            "WriterOnlyColumns = Columns([.. RecordColumnSets.EventWriterOnlyColumns, RecordColumnSets.MonitoringFlagColumn]),", "WriterOnlyColumns = NoColumns,")));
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

            var lines = CodeText(text).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var count = Regex.Matches(lines[i], Regex.Escape(Name)).Count;
                for (var n = 0; n < count; n++)
                    yield return (path.Replace('\\', '/'), lines[i].Trim(), i + 1);
            }
        }
    }

    /// <summary>
    /// <paramref name="text"/> with its line comments removed: a <c>//</c> outside every string and char literal ends the line's
    /// code. Regular, verbatim (<c>@"…"</c>, <c>""</c> escaped), interpolated and raw (<c>"""…"""</c>) strings are kept as they
    /// are, so a <c>//</c> inside one (a URL) does not hide what follows it. Block comments are kept (they count as text, which
    /// can only make the guard fire more). Line breaks are kept, so line numbers match the file.
    /// </summary>
    internal static string CodeText(string text)
    {
        var code = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n')
                    i++;
                continue;
            }

            if (c == '\'')
            {
                var end = i + 1;
                while (end < text.Length && text[end] != '\'' && text[end] != '\n')
                    end += text[end] == '\\' ? 2 : 1;
                end = Math.Min(end + 1, text.Length);
                code.Append(text, i, end - i);
                i = end;
                continue;
            }

            if (c == '"')
            {
                var start = i;
                var prefix = i;
                while (prefix > 0 && text[prefix - 1] is '@' or '$')
                    prefix--;
                var verbatim = text.AsSpan(prefix, i - prefix).Contains('@');
                int end;
                if (i + 2 < text.Length && text[i + 1] == '"' && text[i + 2] == '"')
                {
                    var quotes = 0;
                    while (i + quotes < text.Length && text[i + quotes] == '"')
                        quotes++;
                    var close = text.IndexOf(new string('"', quotes), i + quotes, StringComparison.Ordinal);
                    end = close < 0 ? text.Length : close + quotes;
                }
                else
                {
                    end = i + 1;
                    while (end < text.Length)
                    {
                        if (verbatim && text[end] == '"' && end + 1 < text.Length && text[end + 1] == '"')
                        {
                            end += 2;
                            continue;
                        }

                        if (!verbatim && text[end] == '\\')
                        {
                            end += 2;
                            continue;
                        }

                        if (text[end] == '"' || (!verbatim && text[end] == '\n'))
                            break;
                        end++;
                    }

                    end = Math.Min(end + 1, text.Length);
                }

                code.Append(text, start, end - start);
                i = end;
                continue;
            }

            code.Append(c);
            i++;
        }

        return code.ToString();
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

    // ── The IL scan (uac-r2 pass 2, bypasses i and ii) ─────────────────────────────────────────────────────────────

    /// <summary>
    /// The production assemblies the IL pins scan (uac-r2 pass 3, F3): the BFF, the onboarding job and every assembly in their referenced-assembly
    /// closure (<see cref="Assembly.GetReferencedAssemblies"/>, recursively, each loaded with <see cref="Assembly.Load(AssemblyName)"/>)
    /// whose name starts <c>Spaarke.</c> or <c>Sprk.</c>, in ordinal name order. <see cref="ExpectedProductionAssemblyNames"/> pins
    /// the names exactly, so a new assembly shows up as a diff. <see cref="DerivationServerOwnedColumnsSnapshotTests"/> reads the
    /// same list, and <see cref="RecordInvariantRegistrySourceGuardTests"/> proves that it holds every production assembly that references
    /// <c>Spaarke.Dataverse</c>.
    /// </summary>
    internal static readonly Assembly[] ProductionAssemblies = HostClosure(typeof(Program).Assembly, OnboardingJobHostAssembly.Value);

    /// <summary>The names <see cref="ProductionAssemblies"/> must hold, exactly (ordinal order).</summary>
    private static readonly string[] ExpectedProductionAssemblyNames =
    [
        "Spaarke.Core",
        "Spaarke.Dataverse",
        "Spaarke.Rules",
        "Spaarke.Rules.Data",
        "Spaarke.Scheduling",
        "Sprk.Bff.Api",
        "Sprk.Onboarding.Job",
    ];

    private static readonly Lazy<Type[]> ProductionTypes = new(() => [.. ProductionAssemblies.Distinct().SelectMany(a => a.GetTypes())]);

    /// <summary>The hosts and their <c>Spaarke.</c> / <c>Sprk.</c> referenced-assembly closure, in ordinal name order.</summary>
    private static Assembly[] HostClosure(params Assembly[] hosts)
    {
        var found = new SortedDictionary<string, Assembly>(hosts.ToDictionary(h => h.GetName().Name!), StringComparer.Ordinal);
        var pending = new Stack<Assembly>(hosts);
        while (pending.Count > 0)
        {
            foreach (var reference in pending.Pop().GetReferencedAssemblies())
            {
                if (reference.Name is not { } name
                    || !(name.StartsWith("Spaarke.", StringComparison.Ordinal) || name.StartsWith("Sprk.", StringComparison.Ordinal))
                    || found.ContainsKey(name))
                    continue;

                var loaded = Assembly.Load(reference);
                found[name] = loaded;
                pending.Push(loaded);
            }
        }

        return [.. found.Values];
    }

    [Fact(DisplayName = "uac-r2 pass 3 (F3): the IL pins scan the BFF's and the onboarding job's whole Spaarke./Sprk. referenced-assembly closure, and its names equal the pinned list")]
    public void TheScannedProductionAssemblies_AreTheHostsClosure_Exactly()
    {
        var names = ProductionAssemblies.Select(a => a.GetName().Name!).ToArray();
        Assert.True(names.SequenceEqual(ExpectedProductionAssemblyNames),
            "The Spaarke./Sprk. referenced-assembly closure of the BFF and the onboarding job changed. A new assembly must be reviewed for the IL pins it now feeds " +
            $"(this class and DerivationServerOwnedColumnsSnapshotTests). Expected [{string.Join(", ", ExpectedProductionAssemblyNames)}], " +
            $"found [{string.Join(", ", names)}].");
    }

    private static readonly FieldInfo EventSetField =
        typeof(RecordColumnSets).GetField(nameof(RecordColumnSets.EventWriterOnlyColumns), BindingFlags.Public | BindingFlags.Static)!;

    private static readonly FieldInfo PolicyMapField =
        typeof(RecordColumnSets).GetField(nameof(RecordColumnSets.R1TableColumnPolicies), BindingFlags.Public | BindingFlags.Static)!;

    private static readonly FieldInfo NeverDerivedField =
        typeof(RecordColumnSets).GetField(nameof(RecordColumnSets.NeverDerivedColumns), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// The methods that may touch <c>RecordColumnSets.NeverDerivedColumns</c>, a copy of every engine stamp (uac-r2 pass 3, F3):
    /// its loads AND its stores, each with why.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> NeverDerivedAccessors = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Spaarke.Dataverse.Invariants.RecordColumnSets..cctor"] =
            "The static initializer stores it (its declaration); it never reads it.",
        ["Spaarke.Dataverse.Invariants.RecordInvariantRegistry.DerivedKeyRefusal"] =
            "The registry refuses a derived key in it (derived_hard_column), whatever the derivation declares (a refusal).",
    };

    /// <summary>The methods that may load <c>RecordColumnSets.EventWriterOnlyColumns</c>, each with why.</summary>
    private static readonly IReadOnlyDictionary<string, string> EventSetReaders = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Spaarke.Dataverse.Invariants.RecordColumnSets..cctor"] =
            "The static initializer: the event's row-1 policy (refused by ServerOwnedColumnRule) and NeverDerivedColumns (refused by the registry).",
        ["Sprk.Bff.Api.Services.RecordCreation.RecordTableRules..cctor"] =
            "The static initializer: the event rule's WriterOnlyColumns, which RecordTableRules.RefuseWriterOnlyColumns refuses a payload by.",
    };

    /// <summary>The methods that may load <c>RecordColumnSets.R1TableColumnPolicies</c>, each with why.</summary>
    private static readonly IReadOnlyDictionary<string, string> PolicyMapReaders = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Spaarke.Dataverse.Invariants.RecordInvariants..cctor"] =
            "The static initializer: one ServerOwnedColumnsCheck per R1 table, built with the table's policy (a refusal).",
        ["Spaarke.Dataverse.Invariants.RecordInvariantRegistry.DerivedKeyRefusal"] =
            "The registry judges each derived key against the table's row-1 policy, through ServerOwnedColumnRule (a refusal).",
    };

    /// <summary>The methods that may call a <c>WriterOnlyColumns</c> getter (of a policy or of a record-table rule), each with why.</summary>
    private static readonly IReadOnlyDictionary<string, string> WriterOnlyGetterCallers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Spaarke.Dataverse.Invariants.ServerOwnedColumnRule.FirstServerOwnedColumn"] =
            "Contract row 1's one pure function: a payload or derived key naming a writer-only column is refused.",
        ["Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseWriterOnlyColumns"] =
            "The BFF's writer-only column refusal, asked by every generic writer (uac-r2 U1-U2).",
        ["Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.RefuseAppOnlyWrite"] =
            "Data-onboarding 015 slice 4b: passes the table's writer-only set to the shared AppOnlyColumnRule, whose writer-only arm refuses " +
            "a payload naming one (then RecordTableRules.RefuseWriterOnlyColumns words the refusal); the set is only tested, never written.",
        ["Spaarke.Dataverse.Invariants.AccessColumnsCheck..ctor"] =
            "Data-onboarding 015 slice 4b commit 4: contract row 2 keeps its table's writer-only set to pass to the shared AppOnlyColumnRule, " +
            "whose writer-only arm refuses a payload naming one (a refusal); the set is only tested, never written.",
        ["Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.ColumnPolicyOf"] =
            "Step 2 builds the rule's row-1 policy for ServerOwnedColumnRule (a refusal).",
        ["Spaarke.Dataverse.Invariants.TableColumnPolicy.PrintMembers"] =
            "The record's compiler-generated ToString: it prints the set object (its type name), not its members.",
        ["Sprk.Bff.Api.Services.RecordCreation.RecordTableRule.PrintMembers"] =
            "The record's compiler-generated ToString: it prints the set object (its type name), not its members.",
    };

    [Fact(DisplayName = "uac-r2 pass 2 (bypasses i, ii): in the compiled code, the shared writer-only set, the R1 policy map and every WriterOnlyColumns getter are read only by the reviewed methods")]
    public void TheCompiledReaders_AreExactlyTheReviewedOnes()
    {
        var types = ProductionTypes.Value;
        var problems = new List<string>();
        problems.AddRange(Diff("RecordColumnSets.EventWriterOnlyColumns", FieldLoaders(types, EventSetField), EventSetReaders));
        problems.AddRange(Diff("RecordColumnSets.R1TableColumnPolicies", FieldLoaders(types, PolicyMapField), PolicyMapReaders));
        problems.AddRange(Diff("WriterOnlyColumns getter", WriterOnlyGetterCallersOf(types), WriterOnlyGetterCallers));
        problems.AddRange(Diff("RecordColumnSets.NeverDerivedColumns", FieldLoaders(types, NeverDerivedField, includeStores: true), NeverDerivedAccessors));

        Assert.True(problems.Count == 0,
            "EventWriterOnlyColumns is a refusal set (uac-r2 condition iii). In the compiled code it, the R1 policy map that holds it, and " +
            "every WriterOnlyColumns getter that returns it may be read only by the reviewed refusal methods. A new reader must be reviewed " +
            "by uac-r2 and added with its reason; a reader that stopped must be removed:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "uac-r2 pass 2 controls: a // inside a string before a reference, a compiled ldsfld of the set, and a disallowed read of a policy's WriterOnlyColumns fire; the current tree does not")]
    public void TheBypasses_MustFireAndMustNotFire()
    {
        // Bypass i, in text: a URL's // inside a string no longer hides the reference after it.
        var url = With("src/server/api/Sprk.Bff.Api/Services/Other/Url.cs",
            "var link = \"https://spaarke.example/a\" + RecordColumnSets.EventWriterOnlyColumns.Count;\n");
        Assert.NotEmpty(Unexpected(url));
        Assert.Empty(SourceScan.CodeText(["var link = \"https://spaarke.example/a\" + RecordColumnSets.EventWriterOnlyColumns.Count;"])
            .Split('\n').Where(l => l.Contains(Name, StringComparison.Ordinal))); // the shared stripper it replaces did hide it
        var verbatim = With("src/server/api/Sprk.Bff.Api/Services/Other/Verbatim.cs",
            "var path = @\"c:\\\\x//y\"\"z\" + RecordColumnSets.EventWriterOnlyColumns.Count;\nvar c = '\"'; var d = RecordColumnSets.EventWriterOnlyColumns;\n");
        Assert.Equal(2, Unexpected(verbatim).Length);
        Assert.Empty(Unexpected(With("src/server/api/Sprk.Bff.Api/Services/Other/Doc.cs",
            "var link = \"https://x\"; // RecordColumnSets.EventWriterOnlyColumns\n")));

        // Bypass i and ii, compiled: an ldsfld of the set, and a read of the event policy's WriterOnlyColumns, from methods no
        // pin allows (compiled into this test assembly).
        var fixture = IlCallScan.WithNested(typeof(RefusalOnlyBypassFixture)).ToArray();
        Assert.Contains(FieldLoaders(fixture, EventSetField), m => m.EndsWith(".ReadsTheSet", StringComparison.Ordinal));
        Assert.Contains(FieldLoaders(fixture, PolicyMapField), m => m.EndsWith(".ReadsThePolicysWriterOnlyColumns", StringComparison.Ordinal));
        Assert.Contains(WriterOnlyGetterCallersOf(fixture), m => m.EndsWith(".ReadsThePolicysWriterOnlyColumns", StringComparison.Ordinal));
        Assert.Contains(WriterOnlyGetterCallersOf(fixture), m => m.EndsWith(".ReadsTheRulesWriterOnlyColumns", StringComparison.Ordinal));
        Assert.Contains(FieldLoaders(fixture, EventSetField), m => m.EndsWith(".TakesTheSetsAddress", StringComparison.Ordinal));
        Assert.NotEmpty(Diff("fixture", FieldLoaders(fixture, EventSetField), EventSetReaders));
        Assert.DoesNotContain(FieldLoaders(fixture, EventSetField), m => m.EndsWith(".NamesItInAString", StringComparison.Ordinal));

        // uac-r2 pass 3 (F3): a compiled read of NeverDerivedColumns from a method no pin allows fires.
        Assert.Contains(FieldLoaders(fixture, NeverDerivedField, includeStores: true), m => m.EndsWith(".ReadsTheNeverDerivedSet", StringComparison.Ordinal));
        Assert.NotEmpty(Diff("fixture", FieldLoaders(fixture, NeverDerivedField, includeStores: true), NeverDerivedAccessors));

        // Must not fire: the current tree.
        var types = ProductionTypes.Value;
        Assert.Empty(Diff("tree", FieldLoaders(types, EventSetField), EventSetReaders));
        Assert.Empty(Diff("tree", FieldLoaders(types, PolicyMapField), PolicyMapReaders));
        Assert.Empty(Diff("tree", WriterOnlyGetterCallersOf(types), WriterOnlyGetterCallers));
        Assert.Empty(Diff("tree", FieldLoaders(types, NeverDerivedField, includeStores: true), NeverDerivedAccessors));
    }

    /// <summary>The reviewed-list differences: a found method not in the list (a new reader) and a listed one not found (stale).</summary>
    private static IEnumerable<string> Diff(string what, IReadOnlyCollection<string> found, IReadOnlyDictionary<string, string> allowed) =>
        found.Where(m => !allowed.ContainsKey(m)).Select(m => $"{what}: read by {m}, which is not reviewed")
            .Concat(allowed.Keys.Where(m => !found.Contains(m)).Select(m => $"{what}: {m} is listed but no longer reads it"))
            .Order(StringComparer.Ordinal);

    /// <summary>Every method that loads <paramref name="field"/>: its value, its address or its token. A store is not a load,
    /// unless <paramref name="includeStores"/> is set, when a method that stores it is listed too.</summary>
    private static IReadOnlyCollection<string> FieldLoaders(IEnumerable<Type> types, FieldInfo field, bool includeStores = false)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            foreach (var body in IlCallScan.DeclaredBodies(type))
            {
                foreach (var instruction in IlCallScan.Instructions(body))
                {
                    if (!includeStores && (instruction.OpCode == OpCodes.Stsfld || instruction.OpCode == OpCodes.Stfld))
                        continue;
                    var kind = instruction.OpCode.OperandType;
                    if (kind != OperandType.InlineField && !(kind == OperandType.InlineTok && (instruction.Operand >> 24) is 0x04 or 0x0A))
                        continue;
                    var member = IlCallScan.Resolve(body, instruction.Operand, (m, t, ta, ma) => m.ResolveMember(t, ta, ma));
                    if (member is FieldInfo loaded && loaded.HasSameMetadataDefinitionAs(field))
                        found.Add(Key(type, body));
                }
            }
        }

        return found;
    }

    /// <summary>Every method that calls (or takes the address of) a <c>WriterOnlyColumns</c> getter of a policy or a rule.</summary>
    private static IReadOnlyCollection<string> WriterOnlyGetterCallersOf(IEnumerable<Type> types) =>
        new SortedSet<string>(
            IlCallScan.MethodReferences(types)
                .Where(r => r.Target.Name == "get_" + nameof(TableColumnPolicy.WriterOnlyColumns)
                            && (r.Target.DeclaringType == typeof(TableColumnPolicy) || r.Target.DeclaringType == typeof(RecordTableRule)))
                .Select(r => Key(r.Caller, r.CallerMethod)),
            StringComparer.Ordinal);

    private static string Key(Type caller, MethodBase method) =>
        $"{IlCallScan.Outermost(caller).FullName}.{IlCallScan.SourceMethodName(caller, method)}";
}

/// <summary>Compiled must-fire fixtures for <see cref="EventWriterOnlyColumnsRefusalOnlyGuardTests"/>: each method reads the refusal
/// set a way no pin allows. Never called.</summary>
internal static class RefusalOnlyBypassFixture
{
    internal static int ReadsTheSet() => RecordColumnSets.EventWriterOnlyColumns.Count;

    internal static int ReadsThePolicysWriterOnlyColumns() => RecordColumnSets.R1TableColumnPolicies["sprk_event"].WriterOnlyColumns.Count;

    internal static int ReadsTheRulesWriterOnlyColumns() => RecordTableRules.Get("sprk_event").WriterOnlyColumns.Count;

    internal static bool TakesTheSetsAddress() => Volatile.Read(ref System.Runtime.CompilerServices.Unsafe.AsRef(in RecordColumnSets.EventWriterOnlyColumns)) is not null;

    internal static string NamesItInAString() => "RecordColumnSets.EventWriterOnlyColumns";

    internal static int ReadsTheNeverDerivedSet() => RecordColumnSets.NeverDerivedColumns.Count;
}
