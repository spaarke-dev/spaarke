using System.Xml.Linq;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 023 criterion 4 slice B (uac-r2 condition 2, 2026-12-09): a non-routine close is written by the writer identity,
/// which field-level security does not stop the way it stops the caller. So none of the columns the stage change sets
/// (<see cref="IpStageChange.StageChangeColumns"/>) may be field-secured (<c>IsSecured</c> = 1) while the stage change runs no caller
/// field-level check, and the column set itself is pinned (a column added to it is re-reviewed here). Verified in DEV 2026-12-09 (read-only
/// metadata): all 8 are <c>IsSecured</c> false.
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI).
/// </summary>
/// <remarks>
/// <para><b>Maintenance and limit.</b> The solution source does not carry the IP tables yet (task 046 syncs them,
/// <see cref="IpRightEntityXml"/>). Until it does, this guard pins the column set only and the "not secured" fact rests on the DEV metadata
/// read above. When <c>Entities/sprk_ipright/Entity.xml</c> lands, <see cref="TheRightsSourceIsAbsent_UntilTask046_ThenScanned"/> fails once:
/// delete that ratchet and the scan below runs on the real file. If a column must become secured, the stage change first needs a caller
/// field-level check (and <see cref="CallerFieldLevelCheckExists"/> set with it), with uac-r2's sign-off.</para>
/// </remarks>
public class IpStageChangeFieldSecurityGuardTests
{
    private static readonly string[] ExpectedColumns =
    [
        "sprk_stageid", "sprk_closedreasonid", "sprk_lifecycle", "sprk_st27state", "sprk_st27stage",
        "sprk_approvedbyuserid", "sprk_approvedbycontactid", "sprk_approvedtofileon",
    ];

    /// <summary>Whether <see cref="IpStageChange"/> checks the caller's field-level access before the writer's update. It does not.</summary>
    private const bool CallerFieldLevelCheckExists = false;

    private static string IpRightEntityXml =>
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_ipright", "Entity.xml");

    [Fact(DisplayName = "IP stage change: the column set is exactly the 8 reviewed columns (a change is re-reviewed for field security)")]
    public void TheStageChangeColumnSetIsPinned()
    {
        Assert.Equal(ExpectedColumns.OrderBy(c => c, StringComparer.Ordinal), IpStageChange.StageChangeColumns.OrderBy(c => c, StringComparer.Ordinal));
        Assert.All(IpStageChange.NonRoutineCloseColumns, c => Assert.Contains(c, IpStageChange.StageChangeColumns));
    }

    [Fact(DisplayName = "IP stage change: no stage-change column is field-secured in the solution source without a caller field-level check")]
    public void NoStageChangeColumnIsSecured()
    {
        if (!File.Exists(IpRightEntityXml))
            return; // ratchet below: the source does not carry the table yet (task 046)

        var secured = SecuredColumns(File.ReadAllText(IpRightEntityXml), IpStageChange.StageChangeColumns);
        Assert.True(CallerFieldLevelCheckExists || secured.Count == 0,
            "A column the IP stage change writes as the writer identity is field-secured, and the change runs no caller field-level check:\n  "
            + string.Join("\n  ", secured));
    }

    [Fact(DisplayName = "IP stage change field security ratchet: sprk_ipright is not in the solution source yet (task 046); delete this when it is")]
    public void TheRightsSourceIsAbsent_UntilTask046_ThenScanned()
    {
        Assert.False(File.Exists(IpRightEntityXml),
            "Entities/sprk_ipright/Entity.xml is now in the solution source: delete this ratchet so NoStageChangeColumnIsSecured scans it.");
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

    private static string EntityXml(params (string Column, int Secured)[] attributes) =>
        "<Entity><EntityInfo><entity Name=\"sprk_ipright\"><attributes>"
        + string.Concat(attributes.Select(a =>
            $"<attribute PhysicalName=\"{a.Column}\"><Type>lookup</Type><LogicalName>{a.Column}</LogicalName><IsSecured>{a.Secured}</IsSecured></attribute>"))
        + "</attributes></entity></EntityInfo></Entity>";
}
