using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: a family that a right (<c>sprk_ipright</c>) names can't be deleted. A create that made a family for its one right removes that
/// family when the right's own write faulted, and such a write may have been stored; the platform then refuses the removal and the right keeps its
/// family. That needs CascadeDelete=<c>Restrict</c> on every relationship from <c>sprk_ipfamily</c> to <c>sprk_ipright</c>. Enforced here because the rule
/// lives in solution XML that no compiler or linter reads.
/// </summary>
public class IpRightFamilyDeleteGuardTests
{
    private const string FamilyRelationship = "sprk_ipfamily_ipright_family";

    private static string RelationshipsRoot =>
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Other", "Relationships");

    [Fact(DisplayName = "A family that a right names can't be deleted: every sprk_ipfamily to sprk_ipright relationship restricts it")]
    public void AFamilyThatARightNames_CanNotBeDeleted()
    {
        var files = Directory.EnumerateFiles(RelationshipsRoot, "*.xml", SearchOption.TopDirectoryOnly).ToList();
        Assert.True(files.Count >= 50, $"Found only {files.Count} relationship files under {RelationshipsRoot}; the scan is probably broken.");

        Assert.Empty(Problems(files.Select(f => XDocument.Load(f))));
    }

    [Fact(DisplayName = "Family delete guard control (must not fire): Restrict on both, and other tables' relationships")]
    public void GuardStaysQuietOnTheRealShape() =>
        Assert.Empty(Problems([Relationships(
            (FamilyRelationship, "sprk_ipright", "Restrict"), ("another", "sprk_IPRight", "Restrict"), ("a_memo", "sprk_Memo", "RemoveLink"))]));

    [Theory(DisplayName = "Family delete guard control (must fire): RemoveLink or Cascade, whatever the spelling, or no relationship at all")]
    [InlineData(FamilyRelationship, "RemoveLink", 1)]
    [InlineData(FamilyRelationship, "Cascade", 1)]
    [InlineData("renamed", "Restrict", 1)]
    [InlineData("renamed", "Cascade", 2)]
    public void GuardFires(string name, string cascadeDelete, int problems) =>
        Assert.Equal(problems, Problems([Relationships((name, "sprk_IPRight", cascadeDelete))]).Count);

    private static XDocument Relationships(params (string Name, string Referencing, string CascadeDelete)[] relationships) =>
        new(new XElement("EntityRelationships", relationships.Select(r => new XElement("EntityRelationship",
            new XAttribute("Name", r.Name),
            new XElement("ReferencingEntityName", r.Referencing),
            new XElement("ReferencedEntityName", "sprk_ipfamily"),
            new XElement("CascadeDelete", r.CascadeDelete)))));

    private static List<string> Problems(IEnumerable<XDocument> relationshipFiles)
    {
        var fromFamily = relationshipFiles.SelectMany(d => d.Descendants().Where(e => e.Name.LocalName == "EntityRelationship"))
            .Where(r => Is(r, "ReferencedEntityName", "sprk_ipfamily") && Is(r, "ReferencingEntityName", "sprk_ipright"))
            .ToList();
        var problems = fromFamily
            .Where(r => !Is(r, "CascadeDelete", "Restrict"))
            .Select(r => $"{(string?)r.Attribute("Name")} has CascadeDelete={r.Element("CascadeDelete")?.Value ?? "(none)"}; it must be Restrict.")
            .ToList();
        if (!fromFamily.Any(r => string.Equals((string?)r.Attribute("Name"), FamilyRelationship, StringComparison.OrdinalIgnoreCase)))
            problems.Add($"{FamilyRelationship} was not found.");
        return problems;
    }

    private static bool Is(XElement relationship, string element, string value) =>
        string.Equals(relationship.Element(element)?.Value, value, StringComparison.OrdinalIgnoreCase);
}
