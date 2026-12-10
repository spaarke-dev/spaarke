using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Task 025 (uac-r2 pin, 2026-11-30): the intake claimer column <c>sprk_assignedtointernal</c> on <c>sprk_servicerequest</c>
/// stays NOT field-secured — declared <c>&lt;IsSecured&gt;0&lt;/IsSecured&gt;</c> in every Entity.xml under
/// <c>src/dataverse/solutions</c>, and no script under <c>scripts/</c> secures it or grants field permissions on it.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> A secured null is indistinguishable from unclaimed at read time, so <c>IntakeWorkItemClaimHandler.ClaimOf</c>
/// cannot detect it in code: a caller without the column's read permission would see a claimed request as "unclaimed" and be
/// offered a Claim that fails with 409. uac-r2's pin is that a hidden claimer shows as "Claimed" (no name), never unclaimed.
/// Today the column is unsecured, so a set claimer's id is always in the caller's read and only the NAME can be hidden
/// ("Claimed by someone else", <c>claimedByOther</c>).</para>
/// <para><b>Maintenance.</b> To secure the column, first change the claim read so it can tell "secured" from "empty" (for
/// example an app-only existence check agreed with uac-r2), then update this guard in the same change.</para>
/// <para><b>Script scan scope.</b> A line in a <c>.ps1</c> under <c>scripts/</c> that names the column together with
/// <c>IsSecured</c>, <c>fieldpermission</c> or <c>FieldSecurity</c>. A script that reaches the column only through a variable is
/// not seen; the Entity.xml check is the backstop for anything exported to the solution.</para>
/// <para>Enforced by: <c>IntakeClaimerColumnUnsecuredGuardTests.ClaimerColumnIsNotFieldSecured_ASecuredNullWouldReadAsUnclaimed</c>.</para>
/// </remarks>
public class IntakeClaimerColumnUnsecuredGuardTests
{
    private const string Table = "sprk_servicerequest";
    private const string Column = "sprk_assignedtointernal";

    private static string SolutionsRoot => Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions");
    private static string ScriptsRoot => Path.Combine(SourceScan.RepoRoot, "scripts");

    private static readonly Regex SecuringWord = new("IsSecured|fieldpermission|FieldSecurity", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact(DisplayName = "Task 025: the intake claimer column is not field-secured — a secured null would read as unclaimed and ClaimOf cannot detect it")]
    public void ClaimerColumnIsNotFieldSecured_ASecuredNullWouldReadAsUnclaimed()
    {
        var violations = EntityViolations(ReadDeclarations(SolutionsRoot)).Concat(ScriptViolations(ReadScripts(ScriptsRoot))).ToList();

        Assert.True(violations.Count == 0,
            $"{Column} on {Table} must stay unsecured: a secured null is indistinguishable from unclaimed at read time, so a "
            + "claimed request would show as unclaimed (uac-r2 pin, task 025). Change the claim read first, then this guard:\n  "
            + string.Join("\n  ", violations));
    }

    [Fact(DisplayName = "Claimer-column guard must-not-fire: the real solution declares the column explicitly unsecured and no real script secures it")]
    public void RealSolutionAndScripts_PassTheGuard()
    {
        var declarations = ReadDeclarations(SolutionsRoot);
        Assert.NotEmpty(declarations);
        Assert.All(declarations, d => Assert.False(d.IsSecured, $"{d.File} declares {Column} secured."));
        Assert.Empty(ScriptViolations(ReadScripts(ScriptsRoot)));
    }

    [Fact(DisplayName = "Claimer-column guard must-fire: a secured declaration, a missing IsSecured element, and no declaration at all")]
    public void EntityCheck_FiresOnSecuredMissingAndUndeclared()
    {
        Assert.Contains("secured", Assert.Single(EntityViolations(Parse(EntityXml(Attribute(Column, "<IsSecured>1</IsSecured>")), "a.xml"))));
        Assert.Contains("secured", Assert.Single(EntityViolations(Parse(EntityXml(Attribute(Column, "")), "b.xml"))));
        Assert.Contains("no declaration", Assert.Single(EntityViolations(Parse(EntityXml(Attribute("sprk_other", "<IsSecured>0</IsSecured>")), "c.xml"))));
        Assert.Empty(EntityViolations(Parse(EntityXml(Attribute(Column, "<IsSecured>0</IsSecured>")), "d.xml")));
    }

    [Fact(DisplayName = "Claimer-column guard parse: another table's secured column of the same name does not count")]
    public void EntityParse_OnlyTheServiceRequestTable()
    {
        var otherTable = EntityXml(Attribute(Column, "<IsSecured>1</IsSecured>")).Replace("sprk_ServiceRequest", "sprk_Matter", StringComparison.Ordinal);
        Assert.Empty(Parse(otherTable, "m.xml"));
    }

    [Fact(DisplayName = "Claimer-column guard must-fire: a script line securing the column or granting a field permission on it")]
    public void ScriptCheck_FiresOnSecuringLines_AndNotOnReads()
    {
        var fires = ScriptViolations([
            ("s1.ps1", $"$body = @{{ IsSecured = $true }}; Update-Attribute '{Column}' $body"),
            ("s2.ps1", $"New-Row 'fieldpermissions' @{{ attributelogicalname = '{Column}' }}"),
        ]);
        Assert.Equal(2, fires.Count);

        Assert.Empty(ScriptViolations([
            ("r1.ps1", $"$ai = Get-DvOrNull \"Attributes(LogicalName='{Column}')?$select=AttributeType\""),
            ("r2.ps1", "Set-AttributeSecured -Column 'sprk_intakestage' -IsSecured $true"),
        ]));
    }

    // ------------------------------------------------------------------------------------------------------------------

    internal sealed record Declaration(string File, bool IsSecured);

    private static IReadOnlyList<Declaration> ReadDeclarations(string solutionsRoot) =>
        Directory.EnumerateFiles(solutionsRoot, "Entity.xml", SearchOption.AllDirectories)
            .Where(f => string.Equals(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(f))), "Entities", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => Parse(File.ReadAllText(f), Path.GetRelativePath(SourceScan.RepoRoot, f)))
            .ToList();

    /// <summary>The claimer column's declarations in one Entity.xml when it is <c>sprk_servicerequest</c>'s. Unsecured only on an explicit 0.</summary>
    private static IReadOnlyList<Declaration> Parse(string entityXml, string file)
    {
        var doc = XDocument.Parse(entityXml);
        var table = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value.Trim();
        if (!string.Equals(table, Table, StringComparison.OrdinalIgnoreCase))
            return [];

        return doc.Descendants()
            .Where(e => e.Name.LocalName == "attribute")
            .Where(e => string.Equals(e.Elements().FirstOrDefault(c => c.Name.LocalName == "LogicalName")?.Value.Trim(), Column, StringComparison.OrdinalIgnoreCase))
            .Select(e => new Declaration(file, e.Elements().FirstOrDefault(c => c.Name.LocalName == "IsSecured")?.Value.Trim() != "0"))
            .ToList();
    }

    private static List<string> EntityViolations(IReadOnlyList<Declaration> declarations)
    {
        if (declarations.Count == 0)
            return [$"{Column}: no declaration on {Table} under src/dataverse/solutions, so it cannot be shown unsecured."];

        return declarations.Where(d => d.IsSecured)
            .Select(d => $"{Column}: {d.File} declares it field-secured (IsSecured is not an explicit 0).")
            .ToList();
    }

    private static IEnumerable<(string File, string Text)> ReadScripts(string scriptsRoot) =>
        Directory.EnumerateFiles(scriptsRoot, "*.ps1", SearchOption.AllDirectories)
            .Select(f => (Path.GetRelativePath(SourceScan.RepoRoot, f), File.ReadAllText(f)));

    private static List<string> ScriptViolations(IEnumerable<(string File, string Text)> scripts)
    {
        var violations = new List<string>();
        foreach (var (file, text) in scripts)
        {
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains(Column, StringComparison.OrdinalIgnoreCase) && SecuringWord.IsMatch(lines[i]))
                    violations.Add($"{Column}: {file}:{i + 1} secures it or grants a field permission on it.");
            }
        }

        return violations;
    }

    private static string Attribute(string logicalName, string isSecuredElement) => $"""
        <attribute PhysicalName="{logicalName}">
          <Type>lookup</Type>
          <LogicalName>{logicalName}</LogicalName>
          {isSecuredElement}
        </attribute>
        """;

    private static string EntityXml(params string[] attributes) => $"""
        <Entity>
          <Name LocalizedName="X" OriginalName="X">sprk_ServiceRequest</Name>
          <EntityInfo>
            <entity Name="sprk_ServiceRequest">
              <attributes>
                {string.Join("\n", attributes)}
              </attributes>
            </entity>
          </EntityInfo>
        </Entity>
        """;
}
