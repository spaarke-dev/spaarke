using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #4228: the columns of the AccessMarkerColumns target of <c>scripts/Set-DocumentPointerFieldSecurity.ps1</c> (read from the script, so a
/// column added there and not to the source fails here) and <c>sprk_accessinheritance</c> ship in the SpaarkeMaster solution SOURCE as the
/// scripts apply them live. A managed upgrade replaces what a script added on a stamp, so what the source leaves out is lost at every import.
/// <list type="bullet">
/// <item>a script column: <c>IsSecured</c> 1; "Spaarke BFF-Managed Field Readers" read 4; "Spaarke Access Marker Writers" read/create/update 4;
/// no other profile;</item>
/// <item><c>sprk_accessinheritance</c> on the tables of <c>scripts/Set-AccessInheritanceSchema.ps1</c>: <c>IsSecured</c> 1;
/// "Spaarke BFF-Managed Field Writers" read/create/update 4; no other profile;</item>
/// <item>the writer profile keeps the script's fixed id, so an import adopts the profile a stamp already has, and it is a root component.</item>
/// </list>
/// The profiles' members never travel in a solution: provisioning and the scripts add them per environment.
/// Enforced by: these ArchTests (CI and the Stop hook). Must-fire: a column unsecured, a missing row, a wrong grant, a row in another
/// profile, a script column the source lacks. Must-not-fire: the real source.
/// </summary>
public class AccessMarkerLockSourceGuardTests
{
    private const string MarkerWriterName = "Spaarke Access Marker Writers";
    private const string Reader = InvoiceFamilyFieldLockSourceGuardTests.ReaderProfileName;
    private const string BffWriter = InvoiceFamilyFieldLockSourceGuardTests.WriterProfileName;
    private const string InheritanceColumn = "sprk_accessinheritance";
    private static readonly string[] InheritanceTables = ["sprk_communication", "sprk_project", "sprk_workassignment"];

    private static string Script(string name) => File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", name));

    /// <summary>The script's target: its table.column pairs and its writer profile's name and id.</summary>
    internal static (IReadOnlyList<string> Pairs, string WriterName, string WriterId) Target(string script)
    {
        var block = Regex.Match(script, @"^\s*AccessMarkerColumns\s*=\s*@\{(.*?)^\s{4}\}", RegexOptions.Multiline | RegexOptions.Singleline).Groups[1].Value;
        var list = Regex.Match(block, @"Pairs\s*=\s*@\(([^)]*)\)").Groups[1].Value;
        return (Regex.Matches(list, @"'(sprk_\w+\.sprk_\w+)'").Select(m => m.Groups[1].Value).ToList(),
            Regex.Match(block, @"WriterProfileName\s*=\s*'([^']+)'").Groups[1].Value,
            Regex.Match(block, @"WriterProfileId\s*=\s*'([^']+)'").Groups[1].Value);
    }

    /// <summary>Every way the source differs from the expected locks. Each pair maps to the exact set of (profile, read, create, update).</summary>
    internal static List<string> Problems(
        IReadOnlyDictionary<string, string[]> expected, InvoiceFamilyFieldLockSourceGuardTests.SourceInput source)
    {
        var problems = new List<string>();
        foreach (var (pair, grants) in expected.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var (table, column) = (pair.Split('.', 2)[0], pair.Split('.', 2)[1]);
            var secured = source.Entities.TryGetValue(table, out var entity)
                ? entity.Descendants("attribute").Where(a => (string?)a.Element("LogicalName") == column).Select(a => (string?)a.Element("IsSecured")).ToList()
                : [];
            if (secured is not ["1"])
                problems.Add($"{pair}: IsSecured is [{string.Join(", ", secured)}] in Entity.xml, expected one definition with 1");

            var actual = source.Profiles.Descendants("FieldSecurityProfile")
                .SelectMany(p => p.Descendants("FieldPermission")
                    .Where(r => string.Equals((string?)r.Element("EntityName"), table, StringComparison.OrdinalIgnoreCase)
                                && string.Equals((string?)r.Element("AttributeName"), column, StringComparison.OrdinalIgnoreCase))
                    .Select(r => Grant((string?)p.Attribute("name"), (string?)r.Element("CanRead"), (string?)r.Element("CanCreate"), (string?)r.Element("CanUpdate"))))
                .Order(StringComparer.Ordinal).ToList();
            if (!actual.SequenceEqual(grants.Order(StringComparer.Ordinal), StringComparer.Ordinal))
                problems.Add($"{pair}: rows [{string.Join("; ", actual)}], expected [{string.Join("; ", grants.Order(StringComparer.Ordinal))}]");
        }

        return problems;
    }

    private static string Grant(string? profile, string? read, string? create, string? update) => $"{profile} {read}/{create}/{update}";

    private static Dictionary<string, string[]> Expected(IEnumerable<string> markerPairs)
    {
        var expected = markerPairs.ToDictionary(p => p, _ => new[] { Grant(Reader, "4", "0", "0"), Grant(MarkerWriterName, "4", "4", "4") }, StringComparer.Ordinal);
        foreach (var table in InheritanceTables)
            expected.Add($"{table}.{InheritanceColumn}", [Grant(BffWriter, "4", "4", "4")]);
        return expected;
    }

    private static InvoiceFamilyFieldLockSourceGuardTests.SourceInput Load(IEnumerable<string> pairs) =>
        InvoiceFamilyFieldLockSourceGuardTests.LoadSource(pairs.Select(p => p.Split('.', 2)[0]));

    [Fact(DisplayName = "#4228: the access marker columns, sprk_accessinheritance and their profile rows ship in SpaarkeMaster as the scripts apply them")]
    public void TheSolutionSource_ShipsTheLocks()
    {
        var (pairs, writerName, writerId) = Target(Script("Set-DocumentPointerFieldSecurity.ps1"));
        Assert.Equal(12, pairs.Count);
        Assert.Equal(MarkerWriterName, writerName);

        var expected = Expected(pairs);
        var source = Load(expected.Keys);
        var problems = Problems(expected, source);
        Assert.True(problems.Count == 0, "SpaarkeMaster source differs from the scripts:\n" + string.Join("\n", problems));

        var profile = Assert.Single(source.Profiles.Descendants("FieldSecurityProfile"), p => (string?)p.Attribute("name") == MarkerWriterName);
        Assert.Equal($"{{{writerId}}}", (string?)profile.Attribute("fieldsecurityprofileid"));
        Assert.Equal(pairs.Order(StringComparer.Ordinal),
            profile.Descendants("FieldPermission").Select(r => $"{(string?)r.Element("EntityName")}.{(string?)r.Element("AttributeName")}").Order(StringComparer.Ordinal));

        var solution = XDocument.Load(Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Other", "Solution.xml"));
        Assert.Single(solution.Descendants("RootComponent"), c => (string?)c.Attribute("type") == "70" && (string?)c.Attribute("id") == $"{{{writerId}}}");
    }

    [Fact(DisplayName = "#4228 control: the inheritance tables are the script's tables (a table added there and not here fails)")]
    public void TheInheritanceTables_AreTheScripts()
    {
        var tables = Regex.Match(Script("Set-AccessInheritanceSchema.ps1"), @"^\$Tables\s*=\s*@\(([^)]*)\)", RegexOptions.Multiline).Groups[1].Value;
        Assert.Equal(InheritanceTables, Regex.Matches(tables, @"'(sprk_\w+)'").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "#4228 control: the real source with a column unsecured, a row removed, a wrong grant or a row in another profile fails (must fire)")]
    public void TheRealSource_WithEachDrift_Fails()
    {
        var expected = Expected(Target(Script("Set-DocumentPointerFieldSecurity.ps1")).Pairs);
        var source = Load(expected.Keys);
        Assert.Empty(Problems(expected, source));

        var matter = new XDocument(source.Entities["sprk_matter"]);
        matter.Descendants("attribute").Single(a => (string?)a.Element("LogicalName") == "sprk_accesspermission").Element("IsSecured")!.Value = "0";
        var entities = new Dictionary<string, XDocument>(source.Entities, StringComparer.Ordinal) { ["sprk_matter"] = matter };
        Assert.StartsWith("sprk_matter.sprk_accesspermission: IsSecured is [0]", Assert.Single(Problems(expected, source with { Entities = entities })), StringComparison.Ordinal);

        foreach (var (profile, table, column) in new[]
                 {
                     (Reader, "sprk_todo", "sprk_accesspermission"),
                     (MarkerWriterName, "sprk_communicationthread", "sprk_privacystate"),
                     (BffWriter, "sprk_communication", InheritanceColumn),
                 })
        {
            var removed = new XDocument(source.Profiles);
            Row(removed, profile, table, column).Remove();
            Assert.StartsWith($"{table}.{column}: rows [", Assert.Single(Problems(expected, source with { Profiles = removed })), StringComparison.Ordinal);
        }

        var widened = new XDocument(source.Profiles);
        Row(widened, Reader, "sprk_event", "sprk_accesspermission").Element("CanUpdate")!.Value = "4";
        Assert.StartsWith("sprk_event.sprk_accesspermission: rows [", Assert.Single(Problems(expected, source with { Profiles = widened })), StringComparison.Ordinal);

        var extra = new XDocument(source.Profiles);
        var copy = new XElement(Row(extra, BffWriter, "sprk_project", InheritanceColumn));
        extra.Descendants("FieldSecurityProfile").Single(p => (string?)p.Attribute("name") == Reader).Element("FieldPermissions")!.Add(copy);
        Assert.StartsWith($"sprk_project.{InheritanceColumn}: rows [", Assert.Single(Problems(expected, source with { Profiles = extra })), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "#4228 control: a column added to the script's list and not to the source fails (must fire)")]
    public void AScriptColumnTheSourceLacks_Fails()
    {
        var script = Regex.Replace(Script("Set-DocumentPointerFieldSecurity.ps1"),
            @"(AccessMarkerColumns\s*=\s*@\{\s*Pairs\s*=\s*@\()", "$1 'sprk_matter.sprk_notlocked',");
        var expected = Expected(Target(script).Pairs);
        Assert.Equal(16, expected.Count);
        Assert.Equal(2, Problems(expected, Load(expected.Keys)).Count(p => p.StartsWith("sprk_matter.sprk_notlocked: ", StringComparison.Ordinal)));
    }

    private static XElement Row(XDocument profiles, string profile, string table, string column) =>
        profiles.Descendants("FieldSecurityProfile")
            .Single(p => (string?)p.Attribute("name") == profile)
            .Descendants("FieldPermission")
            .Single(r => (string?)r.Element("EntityName") == table && (string?)r.Element("AttributeName") == column);
}
