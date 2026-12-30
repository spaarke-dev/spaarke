using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ISS-069 (#3753), #4389: column locks that dev got from operator scripts ship in the SpaarkeMaster solution SOURCE, so a new stamp
/// gets them from the import alone. For each column the source says what the script applies live: <c>IsSecured</c> 1 in the
/// table's <c>Entity.xml</c>, one row in "Spaarke BFF-Managed Field Readers" (read 4, create 0, update 0) and one in
/// "Spaarke BFF-Managed Field Writers" (read/create/update 4).
/// <list type="bullet">
/// <item>the DocumentNarrowingLinks target of <c>scripts/Set-DocumentPointerFieldSecurity.ps1</c> (read from the script, so a
/// column added there and not to the source fails here);</item>
/// <item>the stage column of <c>scripts/Add-ServiceRequestIntakeColumns.ps1</c> (<c>$Table</c>, <c>$StageColumn</c>);</item>
/// <item><c>sprk_processingjob.sprk_createdbyperson</c>, <c>sprk_ipwizardrun.sprk_createdbyperson</c>, <c>sprk_iprightlink.sprk_createdbyperson</c> and <c>sprk_iprenewal.sprk_createdbyperson</c> (<c>scripts/Set-ChildRecordCreatorPersonSchema.ps1</c>);</item>
/// <item>the secure flag on every table of <c>scripts/Set-SecureFlagFieldSecurity.ps1</c> (<c>$Column</c> on each of <c>$Tables</c>,
/// read from the script: #4398 added the IP family and right, whose flag a user could set natively);</item>
/// <item>the five person lookups on <c>sprk_importbatch</c> (<see cref="ImportBatchPersonColumns"/>; spaarke-data-onboarding-r1
/// <c>scripts/dataverse/Setup-OnboardingBatchSchema.ps1</c>, whose default profiles are this pair; #4389);</item>
/// <item>the columns <c>scripts/rules/Deploy-RulesSimulationTable.ps1</c> marks <c>Secured = $true</c> on its table
/// (<c>sprk_rulesimulation.sprk_createdbyperson</c>; spaarke-rules-engine-r1).</item>
/// </list>
/// The platform System Administrator profile also holds a row on each column on dev; it is not in the source (the platform grants
/// it), as for every other secured column in <c>Other/FieldSecurityProfiles.xml</c>.
/// Enforced by: these ArchTests (CI and the Stop hook). Must-fire: a column unsecured, a missing row, a row with the wrong grant,
/// a script column the source lacks. Must-not-fire: the real source.
/// </summary>
public class ScriptSecuredColumnsSourceGuardTests
{
    private static readonly (string Name, string Read, string Create, string Update)[] Grants =
    [
        (InvoiceFamilyFieldLockSourceGuardTests.ReaderProfileName, "4", "0", "0"),
        (InvoiceFamilyFieldLockSourceGuardTests.WriterProfileName, "4", "4", "4"),
    ];

    /// <summary>
    /// The person lookups on <c>sprk_importbatch</c> that only the BFF writes (D-ON-23). Listed here, not read from a script: the
    /// onboarding schema script is not on master yet, and the table's <c>Entity.xml</c> is the source these rows guard.
    /// </summary>
    internal static readonly string[] ImportBatchPersonColumns =
        ["sprk_createdbyperson", "sprk_releasedby", "sprk_rolledbackby", "sprk_stagedby", "sprk_triggerpolicyrequestedby"];

    private const string RulesSimulationScript = "rules/Deploy-RulesSimulationTable.ps1";

    private static string Script(string name) => File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", name));

    /// <summary>The (table.column) pairs the scripts lock for the BFF: read from the scripts that list them (document pointers, intake stage, rules simulation), the rest listed here.</summary>
    internal static IReadOnlySet<string> ScriptPairs(string documentPointerScript, string serviceRequestScript, string rulesSimulationScript)
    {
        var pairs = new HashSet<string>(StringComparer.Ordinal);

        var narrowing = Regex.Match(documentPointerScript,
            @"^\s*DocumentNarrowingLinks\s*=\s*@\{\s*Table\s*=\s*'([^']+)'\s*;\s*Columns\s*=\s*@\(([^)]*)\)", RegexOptions.Multiline);
        if (narrowing.Success)
        {
            foreach (Match column in Regex.Matches(narrowing.Groups[2].Value, @"'([^']+)'"))
                pairs.Add($"{narrowing.Groups[1].Value}.{column.Groups[1].Value}");
        }

        // ebilling-r1 #4482: the same script's list of who published, re-dated or retired, and when.
        var people = Regex.Match(documentPointerScript, @"^\s*ProcedurePeople\s*=\s*@\{\s*Pairs\s*=\s*@\(([^)]*)\)", RegexOptions.Multiline);
        foreach (Match pair in Regex.Matches(people.Groups[1].Value, @"'([^']+)'"))
            pairs.Add(pair.Groups[1].Value);

        var table = Regex.Match(serviceRequestScript, @"^\$Table\s*=\s*'([^']+)'", RegexOptions.Multiline);
        var stage = Regex.Match(serviceRequestScript, @"^\$StageColumn\s*=\s*'([^']+)'", RegexOptions.Multiline);
        if (table.Success && stage.Success)
            pairs.Add($"{table.Groups[1].Value}.{stage.Groups[1].Value}");

        var simulation = Regex.Match(rulesSimulationScript, @"^\$Table\s*=\s*'([^']+)'", RegexOptions.Multiline);
        if (simulation.Success)
        {
            foreach (Match column in Regex.Matches(rulesSimulationScript,
                @"^\s*@\{[^\r\n]*\bColumn\s*=\s*'([^']+)'[^\r\n]*\bSecured\s*=\s*\$true\b", RegexOptions.Multiline))
                pairs.Add($"{simulation.Groups[1].Value}.{column.Groups[1].Value}");
        }

        pairs.Add("sprk_processingjob.sprk_createdbyperson");
        // The same script (Set-ChildRecordCreatorPersonSchema.ps1, $Tables) also secures the IP tables' creator column.
        pairs.Add("sprk_ipwizardrun.sprk_createdbyperson");
        pairs.Add("sprk_iprightlink.sprk_createdbyperson");
        pairs.Add("sprk_iprenewal.sprk_createdbyperson");
        foreach (var column in ImportBatchPersonColumns)
            pairs.Add($"sprk_importbatch.{column}");
        return pairs;
    }

    /// <summary>#4398: the (table.column) pairs <c>Set-SecureFlagFieldSecurity.ps1</c> locks — its <c>$Column</c> on each of its <c>$Tables</c>.</summary>
    internal static IReadOnlySet<string> SecureFlagPairs(string secureFlagScript)
    {
        var column = Regex.Match(secureFlagScript, @"^\$Column\s*=\s*'([^']+)'", RegexOptions.Multiline);
        var tables = Regex.Match(secureFlagScript, @"^\$Tables\s*=\s*@\(([^)]*)\)", RegexOptions.Multiline);
        if (!column.Success || !tables.Success)
            return new HashSet<string>(StringComparer.Ordinal);
        return Regex.Matches(tables.Groups[1].Value, @"'([^']+)'")
            .Select(t => $"{t.Groups[1].Value}.{column.Groups[1].Value}")
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Every way the source differs from the locks. Empty when the source ships them.</summary>
    internal static List<string> SourceProblems(IReadOnlySet<string> pairs, InvoiceFamilyFieldLockSourceGuardTests.SourceInput source)
    {
        var problems = new List<string>();
        var profiles = source.Profiles.Descendants("FieldSecurityProfile").ToList();
        foreach (var pair in pairs.Order(StringComparer.Ordinal))
        {
            var (table, column) = (pair.Split('.', 2)[0], pair.Split('.', 2)[1]);
            if (!source.Entities.TryGetValue(table, out var entity))
            {
                problems.Add($"{pair}: no Entities/{table}/Entity.xml in the SpaarkeMaster source");
            }
            else
            {
                var attributes = entity.Descendants("attribute").Where(a => (string?)a.Element("LogicalName") == column).ToList();
                if (attributes.Count != 1)
                    problems.Add($"{pair}: {attributes.Count} attribute definitions in Entity.xml, expected 1");
                else if ((string?)attributes[0].Element("IsSecured") != "1")
                    problems.Add($"{pair} is IsSecured={(string?)attributes[0].Element("IsSecured") ?? "(none)"} in Entity.xml, expected 1");
            }

            foreach (var (name, read, create, update) in Grants)
            {
                var rows = profiles.Where(p => (string?)p.Attribute("name") == name)
                    .SelectMany(p => p.Descendants("FieldPermission"))
                    .Where(r => string.Equals((string?)r.Element("EntityName"), table, StringComparison.OrdinalIgnoreCase)
                                && string.Equals((string?)r.Element("AttributeName"), column, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (rows.Count != 1)
                {
                    problems.Add($"{pair}: '{name}' has {rows.Count} permissions, expected 1");
                    continue;
                }

                var actual = ((string?)rows[0].Element("CanRead"), (string?)rows[0].Element("CanCreate"), (string?)rows[0].Element("CanUpdate"));
                if (actual != (read, create, update))
                    problems.Add($"{pair}: '{name}' is read={actual.Item1} create={actual.Item2} update={actual.Item3}; expected read={read} create={create} update={update}");
            }
        }

        return problems;
    }

    private static (IReadOnlySet<string> Pairs, InvoiceFamilyFieldLockSourceGuardTests.SourceInput Source) Real()
    {
        var pairs = ScriptPairs(Script("Set-DocumentPointerFieldSecurity.ps1"), Script("Add-ServiceRequestIntakeColumns.ps1"), Script(RulesSimulationScript))
            .Union(SecureFlagPairs(Script("Set-SecureFlagFieldSecurity.ps1")))
            .ToHashSet(StringComparer.Ordinal);
        return (pairs, InvoiceFamilyFieldLockSourceGuardTests.LoadSource(pairs.Select(p => p.Split('.', 2)[0])));
    }

    [Fact(DisplayName = "ISS-069: the script-applied BFF column locks (document narrowing links, intake stage, processing job creator, the secure flag, rules simulation person) ship in SpaarkeMaster")]
    public void TheSolutionSource_ShipsTheScriptAppliedLocks()
    {
        var (pairs, source) = Real();
        Assert.True(pairs.SetEquals(["sprk_document.sprk_parentdocument", "sprk_document.sprk_relatedcommunication",
                "sprk_servicerequest.sprk_intakestage", "sprk_processingjob.sprk_createdbyperson", "sprk_rulesimulation.sprk_createdbyperson",
                "sprk_ipwizardrun.sprk_createdbyperson", "sprk_iprightlink.sprk_createdbyperson", "sprk_iprenewal.sprk_createdbyperson",
                "sprk_project.sprk_issecure", "sprk_matter.sprk_issecure", "sprk_workassignment.sprk_issecure", "sprk_invoice.sprk_issecure",
                "sprk_ipfamily.sprk_issecure", "sprk_ipright.sprk_issecure",
                "sprk_procedureversion.sprk_publishedby", "sprk_procedureversion.sprk_publishedon", "sprk_procedureversion.sprk_dateschangedby",
                "sprk_procedureversion.sprk_dateschangedon", "sprk_procedureversion.sprk_retiredby", "sprk_procedureversion.sprk_retiredon",
                "sprk_procedure.sprk_retiredby", "sprk_procedure.sprk_retiredon", "sprk_ratecard.sprk_publishedby", "sprk_ratecard.sprk_publishedon",
                .. ImportBatchPersonColumns.Select(c => $"sprk_importbatch.{c}")]),
            "the scripts' lists parsed to " + string.Join(", ", pairs.Order(StringComparer.Ordinal)) + " — a list changed or its format did");

        var problems = SourceProblems(pairs, source);
        Assert.True(problems.Count == 0,
            "Each column a script locks for the BFF ships locked in SpaarkeMaster: IsSecured=1 in Entity.xml, a 'Spaarke BFF-Managed "
            + "Field Readers' row (read 4) and a 'Spaarke BFF-Managed Field Writers' row (read/create/update 4) in "
            + "Other/FieldSecurityProfiles.xml. Without them a new stamp lets any writer change the column. Problems:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "ISS-069 control: the real source with a column unsecured, a row removed or a wrong grant fails (must fire)")]
    public void TheRealSource_WithEachDrift_Fails()
    {
        var (pairs, source) = Real();
        Assert.Empty(SourceProblems(pairs, source));

        var document = new XDocument(source.Entities["sprk_document"]);
        document.Descendants("attribute").Single(a => (string?)a.Element("LogicalName") == "sprk_parentdocument").Element("IsSecured")!.Value = "0";
        var entities = new Dictionary<string, XDocument>(source.Entities, StringComparer.Ordinal) { ["sprk_document"] = document };
        Assert.Equal(["sprk_document.sprk_parentdocument is IsSecured=0 in Entity.xml, expected 1"],
            SourceProblems(pairs, source with { Entities = entities }));

        var withoutRow = new XDocument(source.Profiles);
        RowsOn(withoutRow, InvoiceFamilyFieldLockSourceGuardTests.WriterProfileName, "sprk_servicerequest", "sprk_intakestage").Single().Remove();
        Assert.Equal(["sprk_servicerequest.sprk_intakestage: 'Spaarke BFF-Managed Field Writers' has 0 permissions, expected 1"],
            SourceProblems(pairs, source with { Profiles = withoutRow }));

        var widened = new XDocument(source.Profiles);
        RowsOn(widened, InvoiceFamilyFieldLockSourceGuardTests.ReaderProfileName, "sprk_processingjob", "sprk_createdbyperson").Single()
            .Element("CanUpdate")!.Value = "4";
        Assert.Equal(["sprk_processingjob.sprk_createdbyperson: 'Spaarke BFF-Managed Field Readers' is read=4 create=0 update=4; expected read=4 create=0 update=0"],
            SourceProblems(pairs, source with { Profiles = widened }));

        var withoutBatchReader = new XDocument(source.Profiles);
        RowsOn(withoutBatchReader, InvoiceFamilyFieldLockSourceGuardTests.ReaderProfileName, "sprk_importbatch", "sprk_releasedby").Single().Remove();
        Assert.Equal(["sprk_importbatch.sprk_releasedby: 'Spaarke BFF-Managed Field Readers' has 0 permissions, expected 1"],
            SourceProblems(pairs, source with { Profiles = withoutBatchReader }));

        var version = new XDocument(source.Entities["sprk_procedureversion"]);
        version.Descendants("attribute").Single(a => (string?)a.Element("LogicalName") == "sprk_publishedby").Element("IsSecured")!.Value = "0";
        Assert.Equal(["sprk_procedureversion.sprk_publishedby is IsSecured=0 in Entity.xml, expected 1"],
            SourceProblems(pairs, source with { Entities = new Dictionary<string, XDocument>(source.Entities, StringComparer.Ordinal) { ["sprk_procedureversion"] = version } }));
    }

    [Fact(DisplayName = "Rules simulation control: the real source with sprk_createdbyperson unsecured, or without either profile row, fails (must fire)")]
    public void TheRulesSimulationPerson_UnsecuredOrWithoutARow_Fails()
    {
        const string pair = "sprk_rulesimulation.sprk_createdbyperson";
        var (pairs, source) = Real();
        Assert.Contains(pair, pairs);
        Assert.Empty(SourceProblems(pairs, source));

        var simulation = new XDocument(source.Entities["sprk_rulesimulation"]);
        simulation.Descendants("attribute").Single(a => (string?)a.Element("LogicalName") == "sprk_createdbyperson").Element("IsSecured")!.Value = "0";
        var entities = new Dictionary<string, XDocument>(source.Entities, StringComparer.Ordinal) { ["sprk_rulesimulation"] = simulation };
        Assert.Equal([$"{pair} is IsSecured=0 in Entity.xml, expected 1"], SourceProblems(pairs, source with { Entities = entities }));

        foreach (var profile in new[] { InvoiceFamilyFieldLockSourceGuardTests.ReaderProfileName, InvoiceFamilyFieldLockSourceGuardTests.WriterProfileName })
        {
            var withoutRow = new XDocument(source.Profiles);
            RowsOn(withoutRow, profile, "sprk_rulesimulation", "sprk_createdbyperson").Single().Remove();
            Assert.Equal([$"{pair}: '{profile}' has 0 permissions, expected 1"], SourceProblems(pairs, source with { Profiles = withoutRow }));
        }
    }

    [Fact(DisplayName = "ISS-069 control: a column added to the script's DocumentNarrowingLinks list and not to the source fails (must fire)")]
    public void AScriptColumnTheSourceLacks_Fails()
    {
        var script = Regex.Replace(Script("Set-DocumentPointerFieldSecurity.ps1"),
            @"(DocumentNarrowingLinks\s*=\s*@\{[^\r\n]*?Columns\s*=\s*@\()", "$1'sprk_notlocked', ", RegexOptions.Multiline);
        var pairs = ScriptPairs(script, Script("Add-ServiceRequestIntakeColumns.ps1"), Script(RulesSimulationScript));
        Assert.Contains("sprk_document.sprk_notlocked", pairs);

        var problems = SourceProblems(pairs, InvoiceFamilyFieldLockSourceGuardTests.LoadSource(pairs.Select(p => p.Split('.', 2)[0])));
        Assert.Contains("sprk_document.sprk_notlocked: 0 attribute definitions in Entity.xml, expected 1", problems);
    }

    [Fact(DisplayName = "#4398 control: the IP family's secure flag unsecured in Entity.xml, or its writer row removed, fails (must fire)")]
    public void TheIpFamilySecureFlag_UnsecuredOrUngranted_Fails()
    {
        var (pairs, source) = Real();
        Assert.Contains("sprk_ipfamily.sprk_issecure", pairs);
        Assert.Empty(SourceProblems(pairs, source));

        var family = new XDocument(source.Entities["sprk_ipfamily"]);
        family.Descendants("attribute").Single(a => (string?)a.Element("LogicalName") == "sprk_issecure").Element("IsSecured")!.Value = "0";
        var entities = new Dictionary<string, XDocument>(source.Entities, StringComparer.Ordinal) { ["sprk_ipfamily"] = family };
        Assert.Equal(["sprk_ipfamily.sprk_issecure is IsSecured=0 in Entity.xml, expected 1"],
            SourceProblems(pairs, source with { Entities = entities }));

        var withoutRow = new XDocument(source.Profiles);
        RowsOn(withoutRow, InvoiceFamilyFieldLockSourceGuardTests.WriterProfileName, "sprk_ipfamily", "sprk_issecure").Single().Remove();
        Assert.Equal(["sprk_ipfamily.sprk_issecure: 'Spaarke BFF-Managed Field Writers' has 0 permissions, expected 1"],
            SourceProblems(pairs, source with { Profiles = withoutRow }));
    }

    private static IEnumerable<XElement> RowsOn(XDocument profiles, string profile, string table, string column) =>
        profiles.Descendants("FieldSecurityProfile")
            .Where(p => (string?)p.Attribute("name") == profile)
            .SelectMany(p => p.Descendants("FieldPermission"))
            .Where(r => (string?)r.Element("EntityName") == table && (string?)r.Element("AttributeName") == column)
            .ToList();
}
