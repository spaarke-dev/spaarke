using System.Text.RegularExpressions;
using System.Xml.Linq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 DEF-40: the field-security targets of <c>scripts/Set-IpFieldSecurity.ps1</c> and the BFF's create-rules registry say the same thing
/// about the IP columns only the application writes. The script reads its columns from <c>scripts/common/IpRenewalExpectedSecuredColumns.psd1</c>, one
/// block per target; this pins that file to <see cref="RecordTableRules"/> both ways:
/// <list type="number">
/// <item>a column of a target is <see cref="RecordTableRule.WriterOnlyColumns"/>, so no generic write can set it: such a write would fail once it is
/// secured. The one exception is pinned (<see cref="CreatedByTheApplication"/>);</item>
/// <item>every writer-only column of the targets' tables is in a target or in <see cref="NotSecured"/> with its reason; a stale entry fails;</item>
/// <item>the columns <c>-Verify</c> names when secured are the ones a change compares with the caller's own read
/// (<see cref="IpKeyChangePersonGuardTests.ComparedOnTheCallersRead"/>), and no target secures one;</item>
/// <item>each target holds exactly the columns written out in <see cref="TargetColumns"/>: a column moved from one target to another fails, because each
/// target has its own confirmation switch and its own go;</item>
/// <item>the Ontology writer's own profile is granted exactly the columns of a non-routine close (<see cref="IpStageChange.NonRoutineCloseColumns"/>)
/// that a target secures;</item>
/// <item>every column the renewal period writers write (their own column sets) is secured by a target, or is in <see cref="WrittenNotSecured"/> with its
/// reason;</item>
/// <item>no target secures a column of an alternate key, and the reason <see cref="InKey"/> is given to key columns only;</item>
/// <item>a column of a target that the SpaarkeMaster source secures has its rows there too: the reader's and the writer's, and the Ontology writer's
/// where its profile is granted the column. A managed import keeps only the rows the package holds, and a secured column without them reads empty
/// (DEF-51). Column by column, so the source may still secure none or some of them.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire controls (a column generic writes may set; a writer-only column left out; a stale
/// reason; two columns swapped between targets; a close column secured without the Ontology writer's profile; a written column without a reason; a key
/// column) and the real list as the must-not-fire control.
/// </summary>
/// <remarks><b>Maintenance.</b> A new writer-only column on one of these tables fires until it is added to a block or to <see cref="NotSecured"/>. A column
/// joins a block with uac-r2's sign-off, and the deployed build that makes it writer-only is what the target's confirmation switch states.</remarks>
public class IpFieldSecurityTargetsGuardTests
{
    private static readonly string[] TargetNames = ["IpRenewalInstruction", "IpRenewalRow", "IpRightLastChangedBy", "IpRightStatus"];

    /// <summary>The exact columns of each target.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> TargetColumns = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["IpRenewalRow"] =
        [
            "sprk_iprenewal.sprk_decidedbyid", "sprk_iprenewal.sprk_decidedon", "sprk_iprenewal.sprk_decision", "sprk_iprenewal.sprk_decisionactor",
            "sprk_iprenewal.sprk_decisionreason", "sprk_iprenewal.sprk_designitemid", "sprk_iprenewal.sprk_duedate", "sprk_iprenewal.sprk_graceperiodend",
            "sprk_iprenewal.sprk_officetimezone", "sprk_iprenewal.sprk_outcome", "sprk_iprenewal.sprk_paidon", "sprk_iprenewal.sprk_periodnumber",
            "sprk_iprenewal.sprk_periodscovered", "sprk_iprenewal.sprk_pipeline", "sprk_iprenewal.sprk_rightid", "sprk_ipright.sprk_nextrenewaldate",
        ],
        ["IpRenewalInstruction"] =
        [
            "sprk_ipfamily.sprk_renewalinstruction", "sprk_ipfamily.sprk_renewalinstructionfromperiod", "sprk_ipfamily.sprk_renewalinstructionsetby",
            "sprk_ipfamily.sprk_renewalinstructionseton", "sprk_ipfamily.sprk_renewalscope", "sprk_ipfamily.sprk_renewalservicestartdate",
            "sprk_ipright.sprk_renewalinstruction", "sprk_ipright.sprk_renewalinstructionfromperiod", "sprk_ipright.sprk_renewalinstructionsetby",
            "sprk_ipright.sprk_renewalinstructionseton", "sprk_ipright.sprk_renewalscope", "sprk_ipright.sprk_renewalservicestartdate",
        ],
        ["IpRightStatus"] = ["sprk_ipright.sprk_closedreasonid", "sprk_ipright.sprk_lifecycle", "sprk_ipright.sprk_stageid"],
        ["IpRightLastChangedBy"] = ["sprk_ipright.sprk_keychangebyid"],
    };

    /// <summary>Not writer-only and still secured: every generic update refuses it, and the BFF's create sends it as the application.</summary>
    private static readonly IReadOnlyDictionary<string, string> CreatedByTheApplication = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["sprk_ipright.sprk_stageid"] = "Fixed after create; the create of a right takes the stage it starts in and writes it as the application (CallerWriteAuthorization.IsStageOfANewRight).",
    };

    private const string Landing = "Landing column: only the import writer writes it. Outside DEF-40's required list.";
    private const string ReferenceNumber = "Reference number: only the allocator writes it (FR-15). Outside DEF-40's required list.";
    private const string InKey = "In an alternate key of its table: Dataverse does not allow column security on a key column.";
    private const string AfterWriterOnly = "Written by the renewal writer only. It joins IpRenewalRow once it is writer-only in RecordTableRules and its sign-off is given.";
    private const string Compared = "Derived from the stage; a change compares it with the caller's own read, so it stays readable to the caller (IpKeyChangePerson).";

    /// <summary>The writer-only columns of the targets' tables that no target secures, each with the reason.</summary>
    internal static readonly IReadOnlyDictionary<string, string> NotSecured = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["sprk_ipfamily.sprk_importbatchid"] = Landing,
        ["sprk_ipfamily.sprk_referencenumberalias"] = ReferenceNumber,
        ["sprk_ipfamily.sprk_referencenumbernorm"] = InKey,
        ["sprk_ipfamily.sprk_sourceasof"] = Landing,
        ["sprk_ipfamily.sprk_sourceetag"] = Landing,
        ["sprk_ipfamily.sprk_sourceid"] = InKey,
        ["sprk_ipfamily.sprk_sourcesystem"] = InKey,
        ["sprk_iprenewal.sprk_importbatchid"] = Landing,
        ["sprk_iprenewal.sprk_sourceasof"] = Landing,
        ["sprk_iprenewal.sprk_sourceetag"] = Landing,
        ["sprk_iprenewal.sprk_sourceid"] = InKey,
        ["sprk_iprenewal.sprk_sourcesystem"] = InKey,
        ["sprk_ipright.sprk_filingbatchid"] = InKey,
        ["sprk_ipright.sprk_importbatchid"] = Landing,
        ["sprk_ipright.sprk_localfields"] = "The list of fields edited on the right itself. A target takes it only once every writer of it writes as the application (IpFieldOwnership).",
        ["sprk_ipright.sprk_referencenumber"] = ReferenceNumber,
        ["sprk_ipright.sprk_referencenumberalias"] = ReferenceNumber,
        ["sprk_ipright.sprk_referencenumbernorm"] = InKey,
        ["sprk_ipright.sprk_sourceasof"] = Landing,
        ["sprk_ipright.sprk_sourceetag"] = Landing,
        ["sprk_ipright.sprk_sourceid"] = InKey,
        ["sprk_ipright.sprk_sourcesystem"] = InKey,
        ["sprk_ipright.sprk_st27stage"] = Compared,
        ["sprk_ipright.sprk_st27state"] = Compared,
        ["sprk_ipright.sprk_wizardmemberkey"] = InKey,
    };

    /// <summary>The columns a renewal period writer writes and no target secures, each with the reason.</summary>
    internal static readonly IReadOnlyDictionary<string, string> WrittenNotSecured = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["sprk_iprenewal.sprk_basisdate"] = AfterWriterOnly,
        ["sprk_iprenewal.sprk_basiskind"] = AfterWriterOnly,
        ["sprk_iprenewal.sprk_engineruleref"] = AfterWriterOnly,
        ["sprk_iprenewal.sprk_engineruleversion"] = AfterWriterOnly,
        ["sprk_iprenewal.sprk_instructiondeadline"] = AfterWriterOnly,
        ["sprk_iprenewal.sprk_originalduedate"] = AfterWriterOnly,
        ["sprk_iprenewal.sprk_name"] = "The row's title, for display; nothing is judged by it.",
        ["sprk_iprenewal." + IpFamilyInvariant.StampColumn] = "The family stamp: the family invariant's writers keep it. It is decided with the parent links of the IP tables.",
    };

    /// <summary>Every column the renewal period writers write ('table.column'), from their own column sets: W3's on the row and on the right, and W5's.</summary>
    internal static IReadOnlySet<string> WrittenByThePeriodWriters() =>
        IpRenewalPeriodWriter.EngineColumns.Concat(IpRenewalPeriodWriter.CreateOnlyColumns).Concat(IpRenewalDecisionRules.W5Columns)
            .Select(c => $"{IpRenewalPeriodWriter.Table}.{c}")
            .Append($"{IpRenewalPeriodWriter.RightTable}.{IpRenewalPeriodWriter.NextRenewalDateColumn}")
            .ToHashSet(StringComparer.Ordinal);

    private static string Script(params string[] parts) => File.ReadAllText(Path.Combine([SourceScan.RepoRoot, "scripts", .. parts]));

    private static string ListText() => Script("common", "IpRenewalExpectedSecuredColumns.psd1");

    /// <summary>The columns ('table.column') of each block of the list.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlySet<string>> Blocks(string psd1) =>
        Regex.Matches(psd1, @"^    (?<b>\w+)\s*=\s*@\{(?<body>.*?)^    \}", RegexOptions.Multiline | RegexOptions.Singleline)
            .ToDictionary(m => m.Groups["b"].Value, m => IpRenewalSettledColumnsFieldSecurityGuardTests.ExpectedColumns(m.Groups["body"].Value), StringComparer.Ordinal);

    /// <summary>Every difference between the targets and the registry, both ways.</summary>
    internal static List<string> Differences(IReadOnlyCollection<string> targeted, IReadOnlyDictionary<string, string> notSecured)
    {
        static (string Table, string Column) Split(string pair) => (pair.Split('.')[0], pair.Split('.')[1]);
        static bool WriterOnly(string pair) => RecordTableRules.Get(Split(pair).Table).WriterOnlyColumns.Contains(Split(pair).Column);

        var problems = targeted.Where(p => !WriterOnly(p) && !(CreatedByTheApplication.ContainsKey(p)
                                               && RecordTableRules.Get(Split(p).Table).FixedAfterCreateColumns.Contains(Split(p).Column)))
            .Select(p => $"{p} is secured by a target, but a generic write may still set it (not in RecordTableRules' WriterOnlyColumns)").ToList();
        problems.AddRange(targeted.Select(p => Split(p).Table).Distinct()
            .SelectMany(t => RecordTableRules.Get(t).WriterOnlyColumns.Select(c => $"{t}.{c}"))
            .Where(p => !targeted.Contains(p) && !notSecured.ContainsKey(p))
            .Select(p => $"{p} is writer-only, but in no target and without a reason in NotSecured"));
        problems.AddRange(notSecured.Keys.Where(p => targeted.Contains(p) || !WriterOnly(p))
            .Select(p => $"{p} is a stale NotSecured entry (now in a target, or no longer writer-only)"));
        return problems.Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Every column a period writer writes that no target secures and no reason names, and every stale reason.</summary>
    internal static List<string> WrittenDifferences(
        IReadOnlyCollection<string> written, IReadOnlyCollection<string> targeted, IReadOnlyDictionary<string, string> notSecured) =>
        written.Where(p => !targeted.Contains(p) && !notSecured.ContainsKey(p))
            .Select(p => $"{p} is written by a renewal period writer, but in no target and without a reason in WrittenNotSecured")
            .Concat(notSecured.Keys.Where(p => targeted.Contains(p) || !written.Contains(p))
                .Select(p => $"{p} is a stale WrittenNotSecured entry (now in a target, or no longer written)"))
            .Order(StringComparer.Ordinal).ToList();

    /// <summary>The columns the Ontology writer's profile must be granted: those of a non-routine close that a target secures.</summary>
    internal static IReadOnlyList<string> OntologyProfileColumns(IEnumerable<string> targeted) =>
        IpStageChange.NonRoutineCloseColumns.Select(c => $"{IpFamilyInvariant.RightTable}.{c}").Intersect(targeted, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();

    /// <summary>The targets whose columns differ from <see cref="TargetColumns"/>.</summary>
    internal static List<string> TargetDifferences(IReadOnlyDictionary<string, IReadOnlySet<string>> blocks) =>
        TargetColumns.Where(t => !blocks.TryGetValue(t.Key, out var columns) || !columns.SetEquals(t.Value)).Select(t => t.Key)
            .Order(StringComparer.Ordinal).ToList();

    /// <summary>The columns ('table.column') of every alternate key in the table's solution source.</summary>
    internal static IReadOnlySet<string> KeyColumns(string table, string entityXml) =>
        Regex.Matches(entityXml, "<EntityKeyAttributes>(?<k>.*?)</EntityKeyAttributes>", RegexOptions.Singleline)
            .SelectMany(m => Regex.Matches(m.Groups["k"].Value, "<AttributeName>(?<c>\\w+)</AttributeName>").Select(c => $"{table}.{c.Groups["c"].Value}"))
            .ToHashSet(StringComparer.Ordinal);

    private static IReadOnlySet<string> KeyColumnsOfTheTargets(IEnumerable<string> targeted) =>
        targeted.Select(p => p.Split('.')[0]).Distinct(StringComparer.Ordinal)
            .SelectMany(t => KeyColumns(t, File.ReadAllText(Path.Combine(
                SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", t, "Entity.xml"))))
            .ToHashSet(StringComparer.Ordinal);

    private static List<string> Targeted(string psd1)
    {
        var blocks = Blocks(psd1);
        return TargetNames.SelectMany(t => blocks[t]).ToList();
    }

    [Fact(DisplayName = "IP field security: the targets' columns and the registry's writer-only columns agree, both ways")]
    public void TheTargetsMatchTheRegistry()
    {
        var targeted = Targeted(ListText());
        var problems = Differences(targeted, NotSecured);
        Assert.True(problems.Count == 0, "scripts/common/IpRenewalExpectedSecuredColumns.psd1 and RecordTableRules disagree:\n  " + string.Join("\n  ", problems));

        Assert.Equal(targeted.Count, targeted.Distinct(StringComparer.Ordinal).Count());
        Assert.All(NotSecured.Values.Concat(CreatedByTheApplication.Values), reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }

    [Fact(DisplayName = "IP field security: each target holds exactly its own columns")]
    public void EachTargetHoldsExactlyItsColumns()
    {
        Assert.Equal(TargetNames, TargetColumns.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(TargetDifferences(Blocks(ListText())));
    }

    [Fact(DisplayName = "IP field security: the Ontology writer's own profile is granted exactly the non-routine close columns that a target secures")]
    public void TheOntologyWritersProfileMatchesTheClose()
    {
        var blocks = Blocks(ListText());
        Assert.Equal(OntologyProfileColumns(Targeted(ListText())), blocks["OntologyWriterProfile"].Order(StringComparer.Ordinal));

        // The profile the engine looks for is the one SpaarkeMaster ships: this name and this fixed id.
        var engine = Script("Set-DocumentPointerFieldSecurity.ps1");
        Assert.Contains($"$OntologyProfileName = '{OntologyProfileName}'", engine);
        Assert.Contains("$OntologyProfileId = '7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f'", engine);
        Assert.Contains("$OntologyProfilePairs = @(Get-IpPair 'OntologyWriterProfile')", engine);
    }

    [Fact(DisplayName = "IP field security: every column a renewal period writer writes is secured by a target or has its reason")]
    public void EveryColumnOfThePeriodWritersIsAskedAbout()
    {
        var problems = WrittenDifferences(WrittenByThePeriodWriters().ToList(), Targeted(ListText()), WrittenNotSecured);
        Assert.True(problems.Count == 0, "Decide each of these columns:\n  " + string.Join("\n  ", problems));
        Assert.All(WrittenNotSecured.Values, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }

    [Fact(DisplayName = "IP field security: every column the period writer's source sets is in the writer's own column sets")]
    public void ThePeriodWritersColumnSetsAreComplete()
    {
        var source = File.ReadAllText(Path.Combine(
            SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", "Services", "Ip", "Renewals", "IpRenewalPeriodWriter.cs"));
        var (set, unnamed) = SetInSource(source);

        Assert.Empty(unnamed);
        Assert.Equal(IpRenewalPeriodWriter.EngineColumns.Count + IpRenewalPeriodWriter.CreateOnlyColumns.Count + 1, set.Count);
        Assert.Contains("OriginalDueDateColumn", set);

        // Controls (must fire): a column set outside the sets, and one set by a literal.
        Assert.Equal("PayerColumn", Assert.Single(SetInSource(source + "\n        row[PayerColumn] = 1;").Unnamed));
        Assert.Equal("\"sprk_payer\"", Assert.Single(SetInSource(source + "\n        row[\"sprk_payer\"] = 1;").Unnamed));
    }

    /// <summary>What <paramref name="source"/> sets by an indexer, by constant name or literal, and those that its two column lists do not name (the
    /// right's next renewal date is the one column of another table).</summary>
    private static (IReadOnlySet<string> Set, IReadOnlyList<string> Unnamed) SetInSource(string source)
    {
        var lists = string.Concat(Regex.Matches(source, @"IReadOnlyList<string> (?:EngineColumns|CreateOnlyColumns)\s*=\s*\[(?<l>[^\]]*)\]").Select(m => m.Groups["l"].Value));
        var named = Regex.Matches(lists, @"\w+").Select(m => m.Value).Append("NextRenewalDateColumn").ToHashSet(StringComparer.Ordinal);
        var set = Regex.Matches(source, @"(?:\brow|\{ ?)\[(?<c>""\w+""|[\w.]+)\]\s*=(?!=)").Select(m => m.Groups["c"].Value).ToHashSet(StringComparer.Ordinal);
        return (set, set.Where(c => !named.Contains(c)).ToList());
    }

    [Fact(DisplayName = "IP field security: no target secures an alternate key column, and that reason is given to key columns only")]
    public void NoTargetSecuresAKeyColumn()
    {
        var targeted = Targeted(ListText());
        var keys = KeyColumnsOfTheTargets(targeted);

        Assert.Empty(targeted.Intersect(keys));
        Assert.Equal(
            NotSecured.Keys.Where(keys.Contains).Order(StringComparer.Ordinal),
            NotSecured.Where(n => n.Value == InKey).Select(n => n.Key).Order(StringComparer.Ordinal));
        Assert.Empty(WrittenNotSecured.Keys.Intersect(keys));

        // Controls: the scan finds the keys of each table, and a key that takes a secured column fires.
        Assert.Equal(["sprk_iprenewal.sprk_sourceid", "sprk_iprenewal.sprk_sourcesystem"],
            keys.Where(k => k.StartsWith("sprk_iprenewal.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Contains("sprk_ipright.sprk_wizardmemberkey", keys);
        Assert.Contains("sprk_ipfamily.sprk_referencenumbernorm", keys);
        Assert.Equal("sprk_iprenewal.sprk_periodnumber", Assert.Single(targeted.Intersect(KeyColumns("sprk_iprenewal",
            "<EntityKeyAttributes>\n<AttributeName>sprk_periodnumber</AttributeName>\n</EntityKeyAttributes>"))));
    }

    private const string OntologyProfileName = "Spaarke Ontology Writer IP Right Writers";

    /// <summary>For each target column that the source secures: every row it needs and the source lacks, or holds with other rights.</summary>
    internal static List<string> SecuredWithoutRows(
        IEnumerable<string> targeted, IReadOnlySet<string> ontologyColumns, InvoiceFamilyFieldLockSourceGuardTests.SourceInput source)
    {
        var secured = targeted.Where(p => source.Entities[p.Split('.')[0]].Descendants("attribute")
            .Any(a => (string?)a.Element("LogicalName") == p.Split('.')[1] && (string?)a.Element("IsSecured") == "1")).ToHashSet(StringComparer.Ordinal);

        // The reader's and the writer's rows: the same check as for every other column a script secures.
        var problems = ScriptSecuredColumnsSourceGuardTests.SourceProblems(secured, source);
        foreach (var pair in secured.Where(ontologyColumns.Contains).Order(StringComparer.Ordinal))
        {
            var rows = RowsOf(source.Profiles, OntologyProfileName, pair)
                .Select(row => $"read={(string?)row.Element("CanRead")} create={(string?)row.Element("CanCreate")} update={(string?)row.Element("CanUpdate")}").ToList();
            if (!rows.SequenceEqual(["read=4 create=0 update=4"]))
                problems.Add($"{pair}: '{OntologyProfileName}' has [{string.Join("; ", rows)}], expected one row, read=4 create=0 update=4");
        }

        return problems;
    }

    private static List<XElement> RowsOf(XDocument profiles, string profile, string pair) =>
        profiles.Descendants("FieldSecurityProfile").Where(p => (string?)p.Attribute("name") == profile)
            .SelectMany(p => p.Descendants("FieldPermission"))
            .Where(row => $"{(string?)row.Element("EntityName")}.{(string?)row.Element("AttributeName")}" == pair).ToList();

    [Fact(DisplayName = "IP field security: a target's column that the solution source secures has its profile rows there too")]
    public void ASecuredColumnOfATargetShipsItsRows()
    {
        var blocks = Blocks(ListText());
        var targeted = Targeted(ListText());
        var source = InvoiceFamilyFieldLockSourceGuardTests.LoadSource(targeted.Select(p => p.Split('.')[0]).Distinct());
        List<string> Problems(InvoiceFamilyFieldLockSourceGuardTests.SourceInput input) => SecuredWithoutRows(targeted, blocks["OntologyWriterProfile"], input);

        var problems = Problems(source);
        Assert.True(problems.Count == 0,
            "The SpaarkeMaster source secures an IP column without the rows its readers and writers need:\n  " + string.Join("\n  ", problems));

        // Controls, one column at a time, for every column: secured without rows fires for each profile, and secured with its rows does not.
        foreach (var pair in targeted)
        {
            var (table, column) = (pair.Split('.')[0], pair.Split('.')[1]);
            var entity = new XDocument(source.Entities[table]);
            entity.Descendants("attribute").Single(a => (string?)a.Element("LogicalName") == column).SetElementValue("IsSecured", "1");
            var needed = new List<(string Profile, string Create, string Update)>
            {
                (InvoiceFamilyFieldLockSourceGuardTests.ReaderProfileName, "0", "0"), (InvoiceFamilyFieldLockSourceGuardTests.WriterProfileName, "4", "4"),
            };
            if (blocks["OntologyWriterProfile"].Contains(pair))
                needed.Add((OntologyProfileName, "0", "4"));

            var bare = new XDocument(source.Profiles);
            foreach (var need in needed)
                RowsOf(bare, need.Profile, pair).ForEach(row => row.Remove());
            var secured = source with
            {
                Entities = new Dictionary<string, XDocument>(source.Entities, StringComparer.Ordinal) { [table] = entity },
                Profiles = bare,
            };
            Assert.Equal(needed.Count, Problems(secured).Count(p => p.StartsWith($"{pair}: ", StringComparison.Ordinal)));

            Assert.Empty(Problems(secured with { Profiles = WithRows(bare, pair, needed) }));
            foreach (var left in needed)
                Assert.Contains($"'{left.Profile}'", Assert.Single(Problems(secured with { Profiles = WithRows(bare, pair, needed.Where(n => n != left)) })));
        }
    }

    private static XDocument WithRows(XDocument profiles, string pair, IEnumerable<(string Profile, string Create, string Update)> rows)
    {
        var document = new XDocument(profiles);
        foreach (var (profile, create, update) in rows)
        {
            var element = document.Descendants("FieldSecurityProfile").SingleOrDefault(p => (string?)p.Attribute("name") == profile);
            if (element is null)
                document.Root!.Add(element = new XElement("FieldSecurityProfile", new XAttribute("name", profile)));
            element.Add(new XElement("FieldPermission",
                new XElement("EntityName", pair.Split('.')[0]), new XElement("AttributeName", pair.Split('.')[1]),
                new XElement("CanRead", "4"), new XElement("CanCreate", create), new XElement("CanUpdate", update)));
        }

        return document;
    }

    [Fact(DisplayName = "IP field security: the list holds the four targets and one column no target secures, which every generic write refuses")]
    public void TheListHoldsTheFourTargets()
    {
        var blocks = Blocks(ListText());

        Assert.Equal(TargetNames.Append("NoTarget").Append("OntologyWriterProfile").Order(StringComparer.Ordinal), blocks.Keys.Order(StringComparer.Ordinal));
        Assert.All(blocks.Values, b => Assert.NotEmpty(b));
        Assert.Equal(["sprk_ipclosedreason_ref.sprk_code"], blocks["NoTarget"]);
        Assert.Contains("sprk_code", RecordTableRules.Get("sprk_ipclosedreason_ref").FixedAfterCreateColumns);
    }

    [Fact(DisplayName = "IP field security: -Verify names exactly the columns compared on the caller's read, and no target secures one")]
    public void TheCallersReadListMatchesTheComparison()
    {
        var line = Regex.Match(ListText(), @"^    ComparedOnTheCallersRead\s*=\s*@\((?<c>[^)]*)\)", RegexOptions.Multiline);
        var listed = Regex.Matches(line.Groups["c"].Value, @"'(sprk_\w+)'").Select(m => m.Groups[1].Value).ToList();

        Assert.Equal(IpKeyChangePersonGuardTests.ComparedOnTheCallersRead.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
        Assert.Empty(listed.Select(c => $"sprk_ipright.{c}").Intersect(Targeted(ListText())));
    }

    [Fact(DisplayName = "IP field security: the one mechanism takes each target's columns from the list, and the entry script names the same targets")]
    public void TheScriptsReadTheList()
    {
        var engine = Script("Set-DocumentPointerFieldSecurity.ps1");
        Assert.Contains("$IpColumnList = Import-PowerShellDataFile -LiteralPath (Join-Path $PSScriptRoot 'common/IpRenewalExpectedSecuredColumns.psd1')", engine);
        Assert.Contains("foreach ($c in $IpColumnList.ComparedOnTheCallersRead)", engine);
        Assert.All(TargetNames, t => Assert.Matches($@"(?m)^    {t} = @\{{\s*Pairs = @\(Get-IpPair '{t}'\)", engine));

        var entry = Regex.Match(Script("Set-IpFieldSecurity.ps1"), @"\[ValidateSet\((?<t>[^)]*)\)\]\[string\]\$Target");
        Assert.Equal(TargetNames, Regex.Matches(entry.Groups["t"].Value, @"'(\w+)'").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "IP field security controls: a column generic writes may set, a writer-only column left out and a stale reason each fire")]
    public void Controls_MustFire()
    {
        var targeted = Targeted(ListText());

        // Payer is a person's column; the filing date is fixed after create but not an application-written create column.
        Assert.StartsWith("sprk_iprenewal.sprk_payer is secured by a target", Assert.Single(Differences([.. targeted, "sprk_iprenewal.sprk_payer"], NotSecured)));
        Assert.StartsWith("sprk_ipright.sprk_filingdate is secured by a target", Assert.Single(Differences([.. targeted, "sprk_ipright.sprk_filingdate"], NotSecured)));

        Assert.StartsWith("sprk_iprenewal.sprk_paidon is writer-only", Assert.Single(Differences([.. targeted.Where(p => p != "sprk_iprenewal.sprk_paidon")], NotSecured)));
        Assert.StartsWith("sprk_ipright.sprk_st27state is writer-only",
            Assert.Single(Differences(targeted, NotSecured.Where(n => n.Key != "sprk_ipright.sprk_st27state").ToDictionary(n => n.Key, n => n.Value))));

        // Two columns swapped between targets 2 and 4: every other check still passes, both targets are named here.
        var swapped = Blocks(ListText().Replace("'sprk_keychangebyid')\r\n    }\r\n    Ontology", "'sprk_renewalscope')\r\n    }\r\n    Ontology", StringComparison.Ordinal)
            .Replace("'sprk_keychangebyid')\n    }\n    Ontology", "'sprk_renewalscope')\n    }\n    Ontology", StringComparison.Ordinal)
            .Replace("sprk_ipright  = @('sprk_renewalinstruction', 'sprk_renewalinstructionfromperiod', 'sprk_renewalinstructionsetby', 'sprk_renewalinstructionseton', 'sprk_renewalscope'",
                "sprk_ipright  = @('sprk_renewalinstruction', 'sprk_renewalinstructionfromperiod', 'sprk_renewalinstructionsetby', 'sprk_renewalinstructionseton', 'sprk_keychangebyid'", StringComparison.Ordinal));
        Assert.Empty(Differences(TargetNames.SelectMany(t => swapped[t]).ToList(), NotSecured));
        Assert.Equal(["IpRenewalInstruction", "IpRightLastChangedBy"], TargetDifferences(swapped));

        // A close column that a target takes is one the Ontology writer's profile must be granted; a column of no close is not.
        var granted = Blocks(ListText())["OntologyWriterProfile"].Order(StringComparer.Ordinal).ToList();
        foreach (var column in new[] { "sprk_ipright.sprk_st27state", "sprk_ipright.sprk_st27stage" })
            Assert.Equal(column, Assert.Single(OntologyProfileColumns([.. targeted, column]).Except(granted)));
        Assert.Equal(granted, OntologyProfileColumns([.. targeted, "sprk_ipright.sprk_filingdate", "sprk_iprenewal.sprk_lifecycle"]));

        // A column a period writer writes, without a reason; and two stale reasons.
        var written = WrittenByThePeriodWriters().ToList();
        Assert.StartsWith("sprk_iprenewal.sprk_payer is written by", Assert.Single(WrittenDifferences([.. written, "sprk_iprenewal.sprk_payer"], targeted, WrittenNotSecured)));
        Assert.StartsWith("sprk_iprenewal.sprk_basisdate is written by",
            Assert.Single(WrittenDifferences(written, targeted, WrittenNotSecured.Where(n => n.Key != "sprk_iprenewal.sprk_basisdate").ToDictionary(n => n.Key, n => n.Value))));
        Assert.Equal(2, WrittenDifferences(written, targeted,
            new Dictionary<string, string>(WrittenNotSecured, StringComparer.Ordinal) { ["sprk_iprenewal.sprk_payer"] = "x", ["sprk_iprenewal.sprk_paidon"] = "x" }).Count);

        var stale = new Dictionary<string, string>(NotSecured, StringComparer.Ordinal) { ["sprk_iprenewal.sprk_payer"] = "x", ["sprk_iprenewal.sprk_paidon"] = "x" };
        Assert.Equal(2, Differences(targeted, stale).Count(p => p.Contains("stale NotSecured entry", StringComparison.Ordinal)));
    }
}
