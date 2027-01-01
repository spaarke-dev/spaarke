using System.Text.RegularExpressions;
using System.Xml.Linq;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Data-onboarding task 041: every table a Signal rule reads as subject or related record carries the Don't Monitor flag
/// (<see cref="RecordColumnSets.MonitoringFlagColumn"/>) in the SpaarkeMaster source, field-secured, with the default No; and the solution's
/// three profiles hold exactly the permissions <c>scripts/dataverse/Setup-OnboardingLandingSchema.ps1</c> plans.
/// </summary>
/// <remarks>
/// The table list comes from the code: (<see cref="PredicateCompiler.EvaluatorGlobalReadableEntities"/> that are
/// <see cref="SignalWriter.VerifiedSubjects"/>) and the related tables of <see cref="PredicateCompiler.VerifiedJoins"/>, without
/// <c>sprk_billingevent</c>: ebilling-r1 decided that its Duplicate check sees history. A table such as <c>sprk_memo</c> needs the column only
/// once it becomes a subject or a related table.
/// </remarks>
public class DontMonitorFlagColumnGuardTests
{
    private const string Column = RecordColumnSets.MonitoringFlagColumn;
    private const string Master = "src/dataverse/solutions/SpaarkeMaster/";

    private static readonly (string Name, string Rights, bool AllTables)[] Profiles =
    [
        ("Spaarke Monitoring Flag Reader", "4/0/0/0", true),
        ("Spaarke Monitoring Flag Writer", "4/4/4/0", true),
        ("Spaarke Onboarding Monitoring Flag Stamp", "4/4/0/0", false),
    ];

    private static string[] TablesFromCode() =>
        PredicateCompiler.EvaluatorGlobalReadableEntities.Intersect(SignalWriter.VerifiedSubjects)
            .Union(PredicateCompiler.VerifiedJoins.Keys.Select(k => k.Related))
            .Except(["sprk_billingevent"])
            .Order(StringComparer.Ordinal).ToArray();

    private static string[] TablesOfTheScript(string variable)
    {
        var script = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", "dataverse", "Setup-OnboardingLandingSchema.ps1"));
        var line = Regex.Match(script, @"^\$" + variable + @" = @\((?<list>[^)]*)\)\r?$", RegexOptions.Multiline);
        Assert.True(line.Success, $"${variable} is not a single-line assignment in the script");
        return Regex.Matches(line.Groups["list"].Value, "'([^']+)'").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
    }

    private static XDocument Load(string relative) => XDocument.Load(Path.Combine(SourceScan.RepoRoot, Master, relative));

    /// <summary>What is wrong with the flag column of <paramref name="table"/> in its Entity.xml, or nothing.</summary>
    private static string[] Problems(string table, XDocument? entity)
    {
        var column = entity?.Descendants("attribute").SingleOrDefault(a => (string?)a.Element("LogicalName") == Column);
        if (column is null) return [$"{table}: no {Column} in its Entity.xml. A subject or related table of a Signal rule needs it."];

        return new[]
        {
            ((string?)column.Element("Type") == "bit", "is not a Yes/No column"),
            ((string?)column.Element("IsSecured") == "1", "is not field-secured"),
            ((string?)column.Element("AppDefaultValue") == "0", "does not default to No"),
        }.Where(c => !c.Item1).Select(c => $"{table}: {Column} {c.Item2}").ToArray();
    }

    private static XDocument? EntityOf(string table)
    {
        var folder = Directory.EnumerateDirectories(Path.Combine(SourceScan.RepoRoot, Master, "Entities"))
            .SingleOrDefault(d => string.Equals(Path.GetFileName(d), table, StringComparison.OrdinalIgnoreCase));
        return folder is null ? null : XDocument.Load(Path.Combine(folder, "Entity.xml"));
    }

    /// <summary>Each permission of a profile as <c>table.column read/create/update/read unmasked</c>.</summary>
    private static string[] Permissions(XElement profile) =>
        profile.Descendants("FieldPermission")
            .Select(p => $"{(string?)p.Element("EntityName")}.{(string?)p.Element("AttributeName")} " +
                $"{(string?)p.Element("CanRead")}/{(string?)p.Element("CanCreate")}/{(string?)p.Element("CanUpdate")}/{(string?)p.Element("CanReadUnmasked")}")
            .Order(StringComparer.Ordinal).ToArray();

    [Fact(DisplayName = "Onboarding 041: every table a Signal rule reads carries the secured Don't Monitor column")]
    public void EveryTableASignalRuleReads_CarriesTheColumn()
    {
        var tables = TablesFromCode();

        Assert.Equal(10, tables.Length);
        Assert.Equal(tables, TablesOfTheScript("MonitoringFlagTables"));
        Assert.Empty(tables.SelectMany(t => Problems(t, EntityOf(t))));
    }

    [Fact(DisplayName = "Onboarding 044: the tables whose rows a load may stamp are the setup script's, and each carries the column")]
    public void TheStampTablesOfTheCode_AreTheScripts()
    {
        var tables = LandingColumns.MonitoringStampTables.Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(TablesOfTheScript("MonitoringStampTables"), tables);
        Assert.Empty(tables.Except(TablesFromCode()));
    }

    /// <summary>The tables whose Entity.xml declares the column.</summary>
    private static string[] TablesDeclaringTheColumn(IEnumerable<string> entityXml) =>
        entityXml.Where(xml => xml.Contains(Column, StringComparison.OrdinalIgnoreCase))
            .SelectMany(xml => XDocument.Parse(xml).Descendants("entity"))
            .Where(e => e.Descendants("attribute").Any(a => string.Equals((string?)a.Element("LogicalName"), Column, StringComparison.OrdinalIgnoreCase)))
            .Select(e => ((string)e.Attribute("Name")!).ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal).ToArray();

    [Fact(DisplayName = "Onboarding 043: no other table declares the Don't Monitor column, sprk_billingevent included")]
    public void NoOtherTableDeclaresTheColumn()
    {
        Assert.NotNull(EntityOf("sprk_billingevent"));
        Assert.Equal(TablesFromCode(), TablesDeclaringTheColumn(AccessModelSourceColumnsGuardTests.RepoEntityFiles().Select(f => f.Xml)));
    }

    [Theory(DisplayName = "Onboarding 043: must fire on a billing event that declares the column; must not fire on another column")]
    [InlineData("sprk_dontmonitor", 1)]
    [InlineData("sprk_dontmonitored", 0)]
    public void TheOtherTablesCheck_Fires(string column, int tables) =>
        Assert.Equal(tables, TablesDeclaringTheColumn(
            [$"<Entity><EntityInfo><entity Name=\"sprk_BillingEvent\"><attributes><attribute><LogicalName>{column}</LogicalName></attribute></attributes></entity></EntityInfo></Entity>"]).Length);

    [Fact(DisplayName = "Onboarding 041: the three Don't Monitor profiles hold exactly the planned permissions, and no other profile holds one")]
    public void TheProfiles_HoldExactlyThePlan()
    {
        var profiles = Load("Other/FieldSecurityProfiles.xml").Descendants("FieldSecurityProfile").ToArray();
        var components = Load("Other/Solution.xml").Descendants("RootComponent").Where(c => (string?)c.Attribute("type") == "70")
            .Select(c => (string?)c.Attribute("id")).ToArray();

        foreach (var (name, rights, allTables) in Profiles)
        {
            var profile = Assert.Single(profiles, p => (string?)p.Attribute("name") == name);
            var tables = allTables ? TablesFromCode() : TablesOfTheScript("MonitoringStampTables");
            Assert.Equal(tables.Select(t => $"{t}.{Column} {rights}").Order(StringComparer.Ordinal), Permissions(profile));
            Assert.Single(components, id => id == (string?)profile.Attribute("fieldsecurityprofileid"));
        }

        Assert.Empty(profiles.Where(p => Profiles.All(planned => planned.Name != (string?)p.Attribute("name")))
            .SelectMany(Permissions).Where(p => p.Contains("." + Column + " ", StringComparison.Ordinal)));
    }

    [Theory(DisplayName = "Onboarding 041: must fire on a missing, unsecured or wrongly defaulted column; must not fire on a sound one")]
    [InlineData("", 1)]
    [InlineData("<attribute><LogicalName>sprk_dontmonitor</LogicalName><Type>bit</Type><IsSecured>0</IsSecured><AppDefaultValue>0</AppDefaultValue></attribute>", 1)]
    [InlineData("<attribute><LogicalName>sprk_dontmonitor</LogicalName><Type>bit</Type><IsSecured>1</IsSecured><AppDefaultValue>1</AppDefaultValue></attribute>", 1)]
    [InlineData("<attribute><LogicalName>sprk_dontmonitor</LogicalName><Type>bit</Type><IsSecured>1</IsSecured><AppDefaultValue>0</AppDefaultValue></attribute>", 0)]
    public void TheColumnCheck_Fires(string attribute, int problems) =>
        Assert.Equal(problems, Problems("sprk_matter", XDocument.Parse($"<Entity><attributes>{attribute}</attributes></Entity>")).Length);
}
