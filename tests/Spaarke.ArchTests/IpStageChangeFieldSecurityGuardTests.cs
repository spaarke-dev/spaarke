using System.Xml.Linq;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 023 criterion 4 slice B (uac-r2 condition 2, 2026-12-09; amended by DEF-40 (c), uac-r2 OQ-2, 2026-12-22): the stage
/// change writes as the application, and a non-routine close as the writer identity, which field-level security does not stop the way it stops
/// the caller. So a column the stage change sets (<see cref="IpStageChange.StageChangeColumns"/>) may be field-secured (<c>IsSecured</c> = 1) only while
/// both writes exist behind the caller's record-rights check and take its result. That is read from the compiled code
/// (<see cref="IpStageChangeAppWriteGuardTests.WritesRequireTheCallerRecordRightsCheck()"/>), never stated here. The column set itself is pinned (a
/// column added to it is re-reviewed here). Verified in DEV 2026-12-09 (read-only metadata): the first 8 are <c>IsSecured</c> false;
/// the ninth, <c>sprk_keychangebyid</c> (who made the change, <see cref="IpKeyChangePerson"/>), is set by the server from its own check.
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI).
/// </summary>
/// <remarks>
/// <para><b>Maintenance and limit.</b> The solution source carries the IP tables since task 046, so <see cref="NoStageChangeColumnIsSecured"/>
/// scans the real <see cref="IpRightEntityXml"/> (the ratchet that failed once when the file landed is deleted). The source secures the three columns of
/// <see cref="ToBeSecured"/>, with their profile rows (<see cref="IpFieldSecurityTargetsGuardTests"/>). The order stays: the BFF first, then the lock
/// (notes/def40-c-stage-change-shape.md §11). If the check is changed, this guard and
/// <see cref="IpStageChangeAppWriteGuardTests"/> fail together: restore the check, or have uac-r2 review the change.</para>
/// <para>The secured columns are three, together (uac-r2, 2026-12-22): the stage, the lifecycle and the closed reason (<see cref="ToBeSecured"/>).</para>
/// </remarks>
public class IpStageChangeFieldSecurityGuardTests
{
    private static readonly string[] ExpectedColumns =
    [
        "sprk_stageid", "sprk_closedreasonid", "sprk_lifecycle", "sprk_st27state", "sprk_st27stage",
        "sprk_approvedbyuserid", "sprk_approvedbycontactid", "sprk_approvedtofileon", "sprk_keychangebyid",
    ];

    /// <summary>The columns that are secured together: by the script in one run, and in the solution source.</summary>
    private static readonly string[] ToBeSecured = ["sprk_closedreasonid", "sprk_lifecycle", "sprk_stageid"];

    /// <summary>The one decision: the columns that are secured although the stage change's writes do not require the caller's record-rights check.</summary>
    internal static List<string> SecuredWithoutTheCheck(string entityXml, IEnumerable<string> columns, bool writesRequireTheCheck) =>
        writesRequireTheCheck ? [] : SecuredColumns(entityXml, columns);

    private static string IpRightEntityXml =>
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_ipright", "Entity.xml");

    [Fact(DisplayName = "IP stage change: the column set is exactly the 9 reviewed columns (a change is re-reviewed for field security)")]
    public void TheStageChangeColumnSetIsPinned()
    {
        Assert.Equal(ExpectedColumns.OrderBy(c => c, StringComparer.Ordinal), IpStageChange.StageChangeColumns.OrderBy(c => c, StringComparer.Ordinal));
        Assert.All(IpStageChange.NonRoutineCloseColumns, c => Assert.Contains(c, IpStageChange.StageChangeColumns));
    }

    [Fact(DisplayName = "IP stage change: no stage-change column is field-secured in the solution source unless its writes require the caller's record-rights check")]
    public void NoStageChangeColumnIsSecured()
    {
        Assert.True(File.Exists(IpRightEntityXml), "Entities/sprk_ipright/Entity.xml is missing from the solution source (task 046 put it there).");

        var xml = File.ReadAllText(IpRightEntityXml);
        var missing = MissingColumns(xml, IpStageChange.StageChangeColumns);
        Assert.True(missing.Count == 0,
            "The solution source's sprk_ipright Entity.xml does not define a column the IP stage change writes, so the field-security scan below "
            + "would pass without checking it (renamed, or dropped by a bad export):\n  " + string.Join("\n  ", missing));

        var secured = SecuredWithoutTheCheck(xml, IpStageChange.StageChangeColumns, IpStageChangeAppWriteGuardTests.WritesRequireTheCallerRecordRightsCheck());
        Assert.True(secured.Count == 0,
            "A column the IP stage change writes as the application or the writer identity is field-secured, and those writes do not require the caller's "
            + "record-rights check:\n  " + string.Join("\n  ", secured));
    }

    [Fact(DisplayName = "IP stage change field security controls: a secured column fires when the check is removed from the write, not while it is there; an unsecured one never")]
    public void ASecuredColumnIsAllowedOnlyWithTheCheck()
    {
        var secured = EntityXml(ToBeSecured.Select(c => (c, 1)).ToArray());
        var unsecured = EntityXml(ToBeSecured.Select(c => (c, 0)).ToArray());
        bool WithTheCheck(string fixture) => IpStageChangeAppWriteGuardTests.FixtureWritesRequireTheCheck(fixture);

        Assert.All(ToBeSecured, c => Assert.Contains(c, IpStageChange.StageChangeColumns));
        Assert.Equal(ToBeSecured,
            SecuredWithoutTheCheck(secured, ExpectedColumns, WithTheCheck(nameof(IpStageChangeUncheckedWriteFixture))).OrderBy(c => c, StringComparer.Ordinal));
        // Each alone fires too (the stage as much as the other two).
        Assert.All(ToBeSecured, c => Assert.Equal([c],
            SecuredWithoutTheCheck(EntityXml((c, 1)), ExpectedColumns, WithTheCheck(nameof(IpStageChangeUncheckedWriteFixture)))));
        Assert.Empty(SecuredWithoutTheCheck(secured, ExpectedColumns, WithTheCheck(nameof(IpStageChangeShippedFixture))));
        Assert.Empty(SecuredWithoutTheCheck(unsecured, ExpectedColumns, WithTheCheck(nameof(IpStageChangeUncheckedWriteFixture))));

        // The real source secures the three, so a write without the check fires on it.
        Assert.Equal(ToBeSecured, SecuredWithoutTheCheck(File.ReadAllText(IpRightEntityXml), ExpectedColumns,
            WithTheCheck(nameof(IpStageChangeUncheckedWriteFixture))).OrderBy(c => c, StringComparer.Ordinal));
    }

    [Fact(DisplayName = "IP stage change field security control (must fire): the scan fails when the right's source lacks a stage-change column, or points at a copy without it")]
    public void ScanFailsWhenAGuardedColumnIsMissing()
    {
        // The real file defines all nine (the guard test above); a copy without sprk_stageid reports it.
        Assert.Empty(MissingColumns(File.ReadAllText(IpRightEntityXml), ExpectedColumns));
        var without = File.ReadAllText(IpRightEntityXml).Replace("sprk_stageid", "sprk_renamedstage", StringComparison.Ordinal);
        Assert.Equal(["sprk_stageid"], MissingColumns(without, ExpectedColumns));

        // The same scan, pointed at a file that holds none of them (an empty entity), reports all nine; and the real file secures exactly the three.
        Assert.Equal(ExpectedColumns.OrderBy(c => c, StringComparer.Ordinal), MissingColumns(EntityXml(("sprk_applicationnumber", 0)), ExpectedColumns).OrderBy(c => c, StringComparer.Ordinal));
        Assert.Equal(ToBeSecured, SecuredColumns(File.ReadAllText(IpRightEntityXml), ExpectedColumns).OrderBy(c => c, StringComparer.Ordinal));
    }

    [Fact(DisplayName = "IP stage change field security control (must fire): a secured stage-change column is reported")]
    public void GuardFiresOnASecuredColumn()
    {
        var found = SecuredColumns(EntityXml(("sprk_stageid", 1), ("sprk_lifecycle", 0), ("sprk_approvedbyuserid", 1)), ExpectedColumns);
        Assert.Equal(["sprk_approvedbyuserid", "sprk_stageid"], found.OrderBy(c => c, StringComparer.Ordinal));
    }

    [Fact(DisplayName = "IP stage change field security control (must not fire): unsecured columns and a secured column outside the set")]
    public void GuardIgnoresUnsecuredAndOtherColumns()
    {
        Assert.Empty(SecuredColumns(EntityXml(("sprk_stageid", 0), ("sprk_closedreasonid", 0), ("sprk_applicationnumber", 1)), ExpectedColumns));
    }

    /// <summary>The <paramref name="columns"/> an <c>Entity.xml</c> marks <c>IsSecured</c> 1 (logical names, case-insensitive).</summary>
    internal static List<string> SecuredColumns(string entityXml, IEnumerable<string> columns)
    {
        var wanted = columns.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return XDocument.Parse(entityXml).Descendants()
            .Where(e => e.Name.LocalName == "attribute")
            .Select(a => (Name: a.Elements().FirstOrDefault(x => x.Name.LocalName == "LogicalName")?.Value?.Trim() ?? string.Empty,
                Secured: a.Elements().FirstOrDefault(x => x.Name.LocalName == "IsSecured")?.Value?.Trim()))
            .Where(a => wanted.Contains(a.Name) && a.Secured == "1")
            .Select(a => a.Name.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The <paramref name="columns"/> an <c>Entity.xml</c> does not define as attributes (logical names, case-insensitive).</summary>
    internal static List<string> MissingColumns(string entityXml, IEnumerable<string> columns)
    {
        var defined = XDocument.Parse(entityXml).Descendants()
            .Where(e => e.Name.LocalName == "attribute")
            .Select(a => a.Elements().FirstOrDefault(x => x.Name.LocalName == "LogicalName")?.Value?.Trim() ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return columns.Where(c => !defined.Contains(c)).Select(c => c.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
    }

    private static string EntityXml(params (string Column, int Secured)[] attributes) =>
        "<Entity><EntityInfo><entity Name=\"sprk_ipright\"><attributes>"
        + string.Concat(attributes.Select(a =>
            $"<attribute PhysicalName=\"{a.Column}\"><Type>lookup</Type><LogicalName>{a.Column}</LogicalName><IsSecured>{a.Secured}</IsSecured></attribute>"))
        + "</attributes></entity></EntityInfo></Entity>";
}
