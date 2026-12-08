using FluentAssertions;
using Spaarke.Rules.Migration.Input;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Input;

/// <summary>
/// Must-fire and must-not-fire controls for the ForbiddenTables guard (task 003 acceptance 4).
/// The guard is the only thing standing between this tool and the credential and personal-data
/// files in the legacy folder, so both directions are pinned.
/// </summary>
public class ForbiddenTablesTests
{
    // --- must fire -------------------------------------------------------------------------

    [Theory]
    [InlineData("tblAppToken.json")]
    [InlineData("tblUserInfo_dss_tracking.json")]
    [InlineData("Sessions_dss_tracking.json")]
    [InlineData("tblAppToken_dss_tracking.json")]
    [InlineData("tblUserInfo.json")]
    [InlineData("Sessions.json")]
    public void IsForbidden_ForTheNamedCredentialAndPersonalDataFiles_ReturnsTrue(string fileName)
    {
        ForbiddenTables.IsForbidden(fileName).Should().BeTrue();
    }

    [Theory]
    [InlineData("TBLAPPTOKEN.JSON")]
    [InlineData("tblappToken.json")]
    [InlineData("SESSIONS_dss_tracking.json")]
    [InlineData("TblUserInfo.json")]
    public void IsForbidden_WhenTheCaseDiffers_ReturnsTrue(string fileName)
    {
        ForbiddenTables.IsForbidden(fileName).Should().BeTrue();
    }

    [Theory]
    [InlineData(@"C:\code_files\spaarke-rules-legacy-data\legacy-json\tblUserInfo.json")]
    [InlineData("/data/legacy-json/Sessions_dss_tracking.json")]
    [InlineData(@"..\legacy-json\tblAppToken.json")]
    [InlineData("  tblAppToken.json")]
    [InlineData(@"C:\legacy-json\tblAppToken.json\")]
    public void IsForbidden_WhenGivenAPathToAForbiddenFile_ReturnsTrue(string path)
    {
        ForbiddenTables.IsForbidden(path).Should().BeTrue();
    }

    [Fact]
    public void EnsureAllowed_ForAForbiddenName_ThrowsBeforeAnyFileAccess()
    {
        // The path does not exist. A file-system call would raise a different exception, so a
        // ForbiddenTableException proves the name was judged before the file system was touched.
        var act = () => ForbiddenTables.EnsureAllowed(@"Z:\does\not\exist\tblAppToken.json");

        act.Should().Throw<ForbiddenTableException>()
            .Which.FileName.Should().Be("tblAppToken.json");
    }

    // --- must not fire ---------------------------------------------------------------------

    [Theory]
    [InlineData("tblRuleDefination.json")]
    [InlineData("tblConditions.json")]
    [InlineData("tblOutcomes.json")]
    [InlineData("tblFieldMapping.json")]
    [InlineData("tblRuleDefination_20201002.json")]
    [InlineData("rule_definition.json")]
    public void IsForbidden_ForAnAllowListedRuleTable_ReturnsFalse(string fileName)
    {
        ForbiddenTables.IsForbidden(fileName).Should().BeFalse();
    }

    [Theory]
    [InlineData("tblRuleDefination_dss_tracking.json")]
    [InlineData("scope_info_dss.json")]
    [InlineData("my_tblAppToken_notes.json")]
    [InlineData(@"C:\code_files\spaarke-rules-legacy-data\legacy-json")]
    [InlineData(@"C:\code_files\spaarke-rules-legacy-data\legacy-json\")]
    [InlineData("")]
    public void IsForbidden_ForOtherNamesAndTheLegacyFolderItself_ReturnsFalse(string pathOrName)
    {
        // The guard is narrow: it names three prefixes. Other DataSync files are kept out by the
        // allow-list, not by this guard, and the legacy folder itself must stay usable.
        ForbiddenTables.IsForbidden(pathOrName).Should().BeFalse();
    }

    [Fact]
    public void EnsureAllowed_ForAnAllowListedRuleTable_DoesNotThrow()
    {
        var act = () => ForbiddenTables.EnsureAllowed("tblRuleDefination.json");

        act.Should().NotThrow();
    }
}
