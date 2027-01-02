using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 046: the solution source declares the two budget lookups of <c>sprk_decisionrecord</c> as
/// <c>scripts/dataverse/Setup-OnboardingBatchSchema.ps1</c> creates them (<c>$DecisionBudgetLookups</c>, <c>$DecisionBatchCascade</c>): schema
/// names with their casing, target, relationship name, cascade, auditing and description.
/// </summary>
public class DecisionRecordBudgetLookupsGuardTests
{
    /// <summary>The cascades a relationship file holds. The script's Merge has no element there.</summary>
    private static readonly string[] Cascades = ["Assign", "Delete", "Archive", "Reparent", "Share", "Unshare", "RollupView"];

    private static string SolutionRoot => Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster");

    private static string Script => File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", "dataverse", "Setup-OnboardingBatchSchema.ps1"));

    private static string EntityXml => File.ReadAllText(Path.Combine(SolutionRoot, "Entities", "sprk_DecisionRecord", "Entity.xml"));

    private static string NamesXml => File.ReadAllText(Path.Combine(SolutionRoot, "Other", "Relationships.xml"));

    private static string RelationshipXml(string file) => File.ReadAllText(Path.Combine(SolutionRoot, "Other", "Relationships", file));

    private static string[] RelationshipFiles => [RelationshipXml("sprk_Budget.xml"), RelationshipXml("sprk_BudgetRevision.xml")];

    [Fact(DisplayName = "The solution source declares the Decision Record's budget lookups as the schema script creates them")]
    public void TheSolutionSourceEqualsTheScript()
    {
        Assert.Equal(2, LookupsOf(Script).Count);
        Assert.Empty(Problems(Script, EntityXml, NamesXml, RelationshipFiles));
    }

    [Theory(DisplayName = "Budget lookup guard control (must fire): one changed value in any of the files")]
    [InlineData("entity", "PhysicalName=\"sprk_RegardingBudget\"", "PhysicalName=\"sprk_regardingbudget\"")]
    [InlineData("entity", "PhysicalName=\"sprk_RegardingBudgetRevision\"", "PhysicalName=\"sprk_RegardingBudgetrevision\"")]
    [InlineData("names", "\"sprk_decisionrecord_regbudgetrevision\"", "\"sprk_decisionrecord_regBudgetRevision\"")]
    [InlineData("relationships", "<ReferencingAttributeName>sprk_RegardingBudgetRevision<", "<ReferencingAttributeName>sprk_regardingbudgetrevision<")]
    [InlineData("relationships", "<NavigationPropertyName>sprk_RegardingBudgetRevision<", "<NavigationPropertyName>sprk_regardingbudgetrevision<")]
    [InlineData("relationships", "<ReferencedEntityName>sprk_BudgetRevision<", "<ReferencedEntityName>sprk_Budget<")]
    [InlineData("relationships", "Name=\"sprk_decisionrecord_regbudgetrevision\"", "Name=\"sprk_decisionrecord_budgetrevision\"")]
    [InlineData("relationships", "<CascadeDelete>RemoveLink<", "<CascadeDelete>Cascade<")]
    [InlineData("script", "Schema = 'sprk_RegardingBudget'", "Schema = 'sprk_Regardingbudget'")]
    [InlineData("script", "Delete = 'RemoveLink'; Archive", "Delete = 'Restrict'; Archive")]
    public void GuardFires(string where, string value, string changed)
    {
        string Change(string name, string text)
        {
            if (name != where) return text;
            Assert.Contains(value, text, StringComparison.Ordinal);
            return text.Replace(value, changed, StringComparison.Ordinal);
        }

        Assert.NotEmpty(Problems(Change("script", Script), Change("entity", EntityXml), Change("names", NamesXml),
            [RelationshipXml("sprk_Budget.xml"), Change("relationships", RelationshipXml("sprk_BudgetRevision.xml"))]));
    }

    private static IReadOnlyList<IReadOnlyDictionary<string, string>> LookupsOf(string script) =>
        Regex.Match(script, @"(?ms)^\$DecisionBudgetLookups = @\((.*?)^\)").Groups[1].Value
            .Split('\n').Where(line => line.Contains("@{", StringComparison.Ordinal)).Select(ValuesOf).ToList();

    private static IReadOnlyDictionary<string, string> ValuesOf(string text) =>
        Regex.Matches(text, @"(\w+) = '([^']*)'").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);

    private static List<string> Problems(string script, string entityXml, string namesXml, IEnumerable<string> relationshipXmls)
    {
        var cascade = ValuesOf(Regex.Match(script, @"(?ms)^\$DecisionBatchCascade = @\{(.*?)^\}").Groups[1].Value);
        var attributes = XDocument.Parse(entityXml).Descendants("attribute").ToList();
        var names = XDocument.Parse(namesXml).Descendants("EntityRelationship").Select(r => (string?)r.Attribute("Name")).ToList();
        var relationships = relationshipXmls.SelectMany(x => XDocument.Parse(x).Descendants("EntityRelationship")).ToList();
        var problems = new List<string>();
        void Check(string what, string? expected, string? actual)
        {
            if (!string.Equals(expected, actual, StringComparison.Ordinal)) problems.Add($"{what}: the script has '{expected}', the solution source '{actual}'");
        }

        foreach (var lookup in LookupsOf(script))
        {
            var (column, schema, name) = (lookup["Column"], lookup["Schema"], lookup["Relationship"]);
            Check($"{schema}, logical name", column, schema.ToLowerInvariant());
            if (attributes.SingleOrDefault(a => (string?)a.Element("LogicalName") == column) is not { } attribute
                || relationships.SingleOrDefault(r => (string?)r.Attribute("Name") == name) is not { } relationship)
            {
                problems.Add($"{column} or its relationship {name} is not declared");
                continue;
            }

            Check($"{column}, schema name", schema, (string?)attribute.Attribute("PhysicalName"));
            Check($"{column}, type", "lookup", (string?)attribute.Element("Type"));
            Check($"{column}, auditing", "1", (string?)attribute.Element("IsAuditEnabled"));
            Check($"{column}, display name", lookup["Display"], (string?)attribute.Descendants("displayname").Single().Attribute("description"));
            Check($"{column}, description", lookup["Description"], (string?)attribute.Descendants("Description").Single().Attribute("description"));
            Check($"{name} in Relationships.xml", name, names.SingleOrDefault(n => n == name));
            Check($"{name}, table", "sprk_decisionrecord", ((string?)relationship.Element("ReferencingEntityName"))?.ToLowerInvariant());
            Check($"{name}, target", lookup["Target"], ((string?)relationship.Element("ReferencedEntityName"))?.ToLowerInvariant());
            Check($"{name}, column", schema, (string?)relationship.Element("ReferencingAttributeName"));
            Check($"{name}, navigation names", $"{schema},{name}",
                string.Join(",", relationship.Descendants("NavigationPropertyName").Select(n => n.Value)));
            foreach (var kind in Cascades)
            {
                Check($"{name}, {kind}", cascade.GetValueOrDefault(kind), (string?)relationship.Element("Cascade" + kind));
            }
        }

        return problems;
    }
}
