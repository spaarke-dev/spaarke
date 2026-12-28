using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 062 (uac-r2 pass 1 F3): <c>sprk_ipfilingtype_ref.sprk_creatingactioncode</c> must stay NOT field-secured
/// (<c>IsSecured</c> = 0). The stage change reads it AS THE CALLER (<c>IpStageChange.BaseDateRefusalAsync</c>) to decide which base date a move
/// out of Planned needs; a field-secured column reads back null for a caller without the profile, which that rule takes for "empty code, no
/// date needed". The raiser reads it app-only, so it would see the real value and the two would disagree (a right allowed out of Planned with
/// no date, and a raise that then has no date). So the column is Spaarke reference data that firms cannot edit, never secured.
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI), over the solution source's <c>Entity.xml</c>.
/// </summary>
/// <remarks>If the column must ever be secured, the stage change first needs the app-only read of the code (and uac-r2's sign-off); change both
/// in one reviewed step. The scan is <see cref="IpStageChangeFieldSecurityGuardTests.SecuredColumns"/> and
/// <see cref="IpStageChangeFieldSecurityGuardTests.MissingColumns"/>, reused.</remarks>
public class IpCreatingActionCodeColumnGuardTests
{
    private const string Column = "sprk_creatingactioncode";

    private static string FilingTypeEntityXml =>
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_ipfilingtype_ref", "Entity.xml");

    [Fact(DisplayName = "IP filing type: sprk_creatingactioncode is defined in the solution source and is not field-secured")]
    public void TheCreatingActionCodeColumnIsDefinedAndUnsecured()
    {
        Assert.True(File.Exists(FilingTypeEntityXml), "Entities/sprk_ipfilingtype_ref/Entity.xml is missing from the solution source.");
        var xml = File.ReadAllText(FilingTypeEntityXml);

        Assert.Empty(IpStageChangeFieldSecurityGuardTests.MissingColumns(xml, [Column]));
        var secured = IpStageChangeFieldSecurityGuardTests.SecuredColumns(xml, [Column]);
        Assert.True(secured.Count == 0,
            "sprk_creatingactioncode is field-secured (IsSecured = 1). The stage change reads it as the caller, so a caller without the field profile "
            + "would read null and be let out of Planned with no base date. It stays unsecured reference data.");
    }

    [Fact(DisplayName = "IP filing type creating code guard control (must fire): a secured column is reported, and so is a source without the column")]
    public void FiresOnASecuredOrMissingColumn()
    {
        Assert.Equal([Column], IpStageChangeFieldSecurityGuardTests.SecuredColumns(EntityXml((Column, 1)), [Column]));
        Assert.Equal([Column], IpStageChangeFieldSecurityGuardTests.MissingColumns(EntityXml(("sprk_other", 0)), [Column]));

        // The real file is the one scanned: renaming the column in a copy of it makes the definition check report it.
        var real = File.ReadAllText(FilingTypeEntityXml);
        Assert.Equal([Column], IpStageChangeFieldSecurityGuardTests.MissingColumns(
            real.Replace(Column, "sprk_renamedcode", StringComparison.Ordinal), [Column]));

        // And flipping the real file's IsSecured for this column is caught: only the column's own flag changes.
        const string off = "<IsSecured>0</IsSecured>";
        var at = real.IndexOf($"<LogicalName>{Column}</LogicalName>", StringComparison.Ordinal);
        Assert.True(at >= 0, "the column is in the source");
        var flag = real.IndexOf(off, at, StringComparison.Ordinal);
        Assert.True(flag > at, "the column's own IsSecured element follows its LogicalName");
        var secured = string.Concat(real.AsSpan(0, flag), "<IsSecured>1</IsSecured>", real.AsSpan(flag + off.Length));
        Assert.Equal([Column], IpStageChangeFieldSecurityGuardTests.SecuredColumns(secured, [Column]));
    }

    [Fact(DisplayName = "IP filing type creating code guard control (must not fire): an unsecured column, and a secured column that is not this one")]
    public void DoesNotFireOnAnUnsecuredColumnOrAnotherSecuredOne()
    {
        Assert.Empty(IpStageChangeFieldSecurityGuardTests.SecuredColumns(EntityXml((Column, 0), ("sprk_other", 1)), [Column]));
        Assert.Empty(IpStageChangeFieldSecurityGuardTests.MissingColumns(EntityXml((Column, 0)), [Column]));
    }

    private static string EntityXml(params (string Column, int Secured)[] attributes) =>
        "<Entity><EntityInfo><entity Name=\"sprk_ipfilingtype_ref\"><attributes>"
        + string.Concat(attributes.Select(a =>
            $"<attribute PhysicalName=\"{a.Column}\"><Type>nvarchar</Type><LogicalName>{a.Column}</LogicalName><IsSecured>{a.Secured}</IsSecured></attribute>"))
        + "</attributes></entity></EntityInfo></Entity>";
}
