using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405h: <c>sprk_event.sprk_engineseal</c> ships locked in the solution SOURCE, so an environment gets the lock from the
/// import alone: <c>IsSecured</c> 1 in the table's <c>Entity.xml</c>, and one row in <c>Other/FieldSecurityProfiles.xml</c>, "Spaarke Rules Engine
/// Field Writers" with read, create and update 4. No other profile has any grant on it.
/// </summary>
/// <remarks>
/// <para><b>Why its own guard.</b> The seal shows that an engine event still carries the stamps the engine gave it. That holds while only the BFF's
/// application users can write the column. <see cref="ScriptSecuredColumnsSourceGuardTests"/> asks for the BFF reader and writer pair; this column has
/// the engine's writer profile only, because nobody but the engine reads it.</para>
/// <para>The platform System Administrator profile also holds a row in an environment; the platform grants it, so it is not in the source. The live
/// state is checked by <c>scripts/rules/Deploy-RulesEventSchema.ps1 -Verify</c>.</para>
/// <para>Enforced by: these ArchTests (CI and the Stop hook). Must fire: the column unsecured, undeclared or declared twice; the writer row missing,
/// doubled or with another grant; a create, update or read grant in another profile. Must not fire: the real source; a row that grants nothing.</para>
/// </remarks>
public sealed class EngineSealColumnLockSourceGuardTests
{
    private const string Table = "sprk_event";
    private const string Column = "sprk_engineseal";
    private const string Writers = "Spaarke Rules Engine Field Writers";
    private const string OtherProfile = "Spaarke Rules Engine Field Readers";

    private static readonly string[] Grants = ["CanRead", "CanCreate", "CanUpdate", "CanReadUnmasked"];

    [Fact(DisplayName = "405h: the engine seal column ships field-secured, granted to the rules engine's writer profile only")]
    public void TheSource_ShipsTheLock()
    {
        var problems = Problems(RealEntity(), RealProfiles());

        Assert.True(problems.Count == 0,
            $"{Table}.{Column} is written by the BFF's application users only. Keep <IsSecured>1</IsSecured> in Entity.xml and exactly one granting row, "
            + $"'{Writers}' with read, create and update 4, in Other/FieldSecurityProfiles.xml. Problems:\n" + string.Join("\n", problems));
    }

    [Theory(DisplayName = "405h control: the real column unsecured, without the element, undeclared or declared twice fails (must fire)")]
    [InlineData("zero", "IsSecured is 0 in Entity.xml, expected 1")]
    [InlineData("missing", "IsSecured is (none) in Entity.xml, expected 1")]
    [InlineData("undeclared", "0 attribute definitions in Entity.xml, expected 1")]
    [InlineData("twice", "2 attribute definitions in Entity.xml, expected 1")]
    public void TheRealColumn_WithADrift_Fails(string drift, string expected)
    {
        var entity = RealEntity();
        var attribute = Attributes(entity).Single();
        switch (drift)
        {
            case "zero": attribute.Element("IsSecured")!.Value = "0"; break;
            case "missing": attribute.Element("IsSecured")!.Remove(); break;
            case "undeclared": attribute.Remove(); break;
            default: attribute.AddAfterSelf(new XElement(attribute)); break;
        }

        Assert.Equal([expected], Problems(entity, RealProfiles()));
    }

    [Theory(DisplayName = "405h control: the real writer row removed, doubled or with another grant fails (must fire)")]
    [InlineData("removed", "'" + Writers + "' has 0 rows, expected 1")]
    [InlineData("doubled", "'" + Writers + "' has 2 rows, expected 1")]
    [InlineData("narrowed", "'" + Writers + "' is read=4 create=0 update=4, expected 4 for each")]
    public void TheRealWriterRow_WithADrift_Fails(string drift, string expected)
    {
        var profiles = RealProfiles();
        var row = Rows(Profile(profiles, Writers)).Single();
        switch (drift)
        {
            case "removed": row.Remove(); break;
            case "doubled": row.AddAfterSelf(new XElement(row)); break;
            default: row.Element("CanCreate")!.Value = "0"; break;
        }

        Assert.Equal([expected], Problems(RealEntity(), profiles));
    }

    [Theory(DisplayName = "405h control: any one grant on the column in another profile fails (must fire); a row that grants nothing does not")]
    [InlineData("CanRead", true)]
    [InlineData("CanCreate", true)]
    [InlineData("CanUpdate", true)]
    [InlineData("CanReadUnmasked", true)]
    [InlineData(null, false)]
    public void ARowInAnotherProfile_FailsWhenItGrantsAnything(string? granted, bool fails)
    {
        var profiles = RealProfiles();
        var row = new XElement(Rows(Profile(profiles, Writers)).Single());
        foreach (var grant in Grants)
            row.SetElementValue(grant, grant == granted ? "4" : "0");
        Profile(profiles, OtherProfile).Descendants("FieldPermission").First().AddAfterSelf(row);

        Assert.Equal(fails ? [$"'{OtherProfile}' grants {granted}; only '{Writers}' may have a grant"] : [], Problems(RealEntity(), profiles));
    }

    /// <summary>Every way the source differs from the lock. Empty when it ships it.</summary>
    private static List<string> Problems(XDocument entity, XDocument profiles)
    {
        var problems = new List<string>();
        var attributes = Attributes(entity);
        if (attributes.Count != 1)
            problems.Add($"{attributes.Count} attribute definitions in Entity.xml, expected 1");
        else if ((string?)attributes[0].Element("IsSecured") != "1")
            problems.Add($"IsSecured is {(string?)attributes[0].Element("IsSecured") ?? "(none)"} in Entity.xml, expected 1");

        var writerRows = profiles.Descendants("FieldSecurityProfile").Where(p => (string?)p.Attribute("name") == Writers).SelectMany(Rows).ToList();
        if (writerRows.Count != 1)
        {
            problems.Add($"'{Writers}' has {writerRows.Count} rows, expected 1");
        }
        else
        {
            string? Of(string grant) => (string?)writerRows[0].Element(grant);
            if ((Of("CanRead"), Of("CanCreate"), Of("CanUpdate")) != ("4", "4", "4"))
                problems.Add($"'{Writers}' is read={Of("CanRead")} create={Of("CanCreate")} update={Of("CanUpdate")}, expected 4 for each");
        }

        foreach (var profile in profiles.Descendants("FieldSecurityProfile").Where(p => (string?)p.Attribute("name") != Writers))
        {
            // Anything but an explicit 0 counts as a grant.
            foreach (var grant in Rows(profile).SelectMany(row => Grants.Where(g => (string?)row.Element(g) != "0")))
                problems.Add($"'{(string?)profile.Attribute("name")}' grants {grant}; only '{Writers}' may have a grant");
        }

        return problems;
    }

    private static List<XElement> Attributes(XDocument entity) =>
        entity.Descendants("attribute").Where(a => string.Equals((string?)a.Element("LogicalName"), Column, StringComparison.OrdinalIgnoreCase)).ToList();

    private static List<XElement> Rows(XElement profile) =>
        profile.Descendants("FieldPermission")
            .Where(r => string.Equals((string?)r.Element("EntityName"), Table, StringComparison.OrdinalIgnoreCase)
                        && string.Equals((string?)r.Element("AttributeName"), Column, StringComparison.OrdinalIgnoreCase))
            .ToList();

    private static XElement Profile(XDocument profiles, string name) =>
        profiles.Descendants("FieldSecurityProfile").Single(p => (string?)p.Attribute("name") == name);

    private static string Master => Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster");

    // The folder is spelled sprk_Event; found whatever its case, as CI's file system is case-sensitive.
    private static XDocument RealEntity() =>
        XDocument.Load(Path.Combine(Directory.EnumerateDirectories(Path.Combine(Master, "Entities"))
            .Single(d => string.Equals(Path.GetFileName(d), Table, StringComparison.OrdinalIgnoreCase)), "Entity.xml"));

    private static XDocument RealProfiles() => XDocument.Load(Path.Combine(Master, "Other", "FieldSecurityProfiles.xml"));
}
