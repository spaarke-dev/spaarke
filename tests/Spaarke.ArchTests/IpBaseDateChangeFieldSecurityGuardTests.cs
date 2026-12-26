using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 B4: the typed base-date change (<c>IpBaseDateChange</c>) is checked as the caller (Write on the right) and written as
/// the application, which field-level security does not stop the way it stops the caller. So neither base date
/// (<see cref="IpBaseDateRule.BaseDateColumns"/>) may be field-secured (<c>IsSecured</c> = 1) while the change runs no caller field-level check,
/// and the column set is pinned. Same scan and reasoning as <see cref="IpStageChangeFieldSecurityGuardTests"/> (whose controls cover the scan).
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI), over the solution source's <c>Entity.xml</c>.
/// </summary>
public class IpBaseDateChangeFieldSecurityGuardTests
{
    private static readonly string[] ExpectedColumns = ["sprk_filingdate", "sprk_nationalphaseentrydate"];

    /// <summary>Whether the base-date change checks the caller's field-level access before the application's write. It does not.</summary>
    private const bool CallerFieldLevelCheckExists = false;

    private static string IpRightEntityXml =>
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_ipright", "Entity.xml");

    [Fact(DisplayName = "IP base-date change: the column set is exactly the 2 reviewed base dates")]
    public void TheBaseDateColumnSetIsPinned() =>
        Assert.Equal(ExpectedColumns, IpBaseDateRule.BaseDateColumns);

    [Fact(DisplayName = "IP base-date change: neither base date is field-secured in the solution source without a caller field-level check")]
    public void NoBaseDateColumnIsSecured()
    {
        Assert.True(File.Exists(IpRightEntityXml), "Entities/sprk_ipright/Entity.xml is missing from the solution source.");
        var xml = File.ReadAllText(IpRightEntityXml);

        Assert.Empty(IpStageChangeFieldSecurityGuardTests.MissingColumns(xml, IpBaseDateRule.BaseDateColumns));
        var secured = IpStageChangeFieldSecurityGuardTests.SecuredColumns(xml, IpBaseDateRule.BaseDateColumns);
        Assert.True(CallerFieldLevelCheckExists || secured.Count == 0,
            "A base date the IP base-date change writes as the application is field-secured, and the change runs no caller field-level check:\n  "
            + string.Join("\n  ", secured));
    }

    [Fact(DisplayName = "IP base-date change field security control (must fire / must not fire): a secured copy is reported, the real file is clean")]
    public void GuardFiresOnASecuredCopy()
    {
        var real = File.ReadAllText(IpRightEntityXml);
        Assert.Empty(IpStageChangeFieldSecurityGuardTests.SecuredColumns(real, ExpectedColumns));

        // The filing date's attribute block with IsSecured flipped: reported; the other date stays clean.
        var start = real.IndexOf("<attribute PhysicalName=\"sprk_FilingDate\">", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var at = real.IndexOf("<IsSecured>0</IsSecured>", start, StringComparison.Ordinal);
        var secured = real[..at] + "<IsSecured>1</IsSecured>" + real[(at + "<IsSecured>0</IsSecured>".Length)..];
        Assert.Equal(["sprk_filingdate"], IpStageChangeFieldSecurityGuardTests.SecuredColumns(secured, ExpectedColumns));
    }
}
