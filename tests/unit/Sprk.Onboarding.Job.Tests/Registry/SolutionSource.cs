using System.Xml.Linq;

namespace Sprk.Onboarding.Job.Tests.Registry;

/// <summary>One column of a table, as the solution source states it.</summary>
internal sealed record SolutionColumn(
    string Name,
    string Type,
    bool IsSecured,
    bool CanCreate,
    bool CanUpdate,
    IReadOnlyDictionary<int, int> StateByStatus,
    IReadOnlySet<string> Options);

/// <summary>One lookup of a table, as the solution source states it; <paramref name="Targets"/>: how many tables it can point at.</summary>
internal sealed record SolutionLookup(string NavigationProperty, string TargetTable, int Targets = 1);

/// <summary>One table's metadata: its <c>Entity.xml</c> and the relationships in which it is the referencing table.</summary>
internal sealed record SolutionTable(
    string Table,
    string EntitySet,
    IReadOnlyDictionary<string, SolutionColumn> Columns,
    IReadOnlyDictionary<string, SolutionLookup> Lookups,
    IReadOnlyDictionary<string, IReadOnlyList<string>> AlternateKeys)
{
    /// <summary>
    /// The primary key column, or null when the export holds none. That is how a table of the platform is told from one of ours: the
    /// solution carries only the columns we added to it.
    /// </summary>
    public string? PrimaryKey => Columns.Values.FirstOrDefault(c => c.Type == "primarykey")?.Name;
}

/// <summary>Reads table metadata from the solution source in the repository (<c>src/dataverse/solutions/SpaarkeMaster</c>).</summary>
internal static class SolutionSource
{
    private static readonly string Solution = Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster");

    private static readonly Lazy<Dictionary<string, string>> EntityFiles = new(() =>
        Directory.EnumerateDirectories(Path.Combine(Solution, "Entities"))
            .Select(folder => Path.Combine(folder, "Entity.xml"))
            .Where(File.Exists)
            .ToDictionary(file => Path.GetFileName(Path.GetDirectoryName(file)!).ToLowerInvariant(), StringComparer.Ordinal));

    private static readonly Lazy<ILookup<string, (string Column, SolutionLookup Lookup)>> Lookups = new(() =>
        Directory.EnumerateFiles(Path.Combine(Solution, "Other", "Relationships"), "*.xml")
            .SelectMany(file => XDocument.Load(file).Descendants("EntityRelationship"))
            .Where(r => r.Element("ReferencingAttributeName") is not null)
            .ToLookup(
                r => Lower(r, "ReferencingEntityName"),
                r => (Lower(r, "ReferencingAttributeName"), new SolutionLookup(
                    r.Descendants("EntityRelationshipRole")
                        .Where(role => role.Element("RelationshipRoleType")?.Value == "1")
                        .Select(role => role.Element("NavigationPropertyName")?.Value).FirstOrDefault() ?? string.Empty,
                    Lower(r, "ReferencedEntityName"))),
                StringComparer.Ordinal));

    /// <summary>The metadata of <paramref name="table"/>, or null when the solution does not hold the table.</summary>
    public static SolutionTable? Table(string table)
    {
        if (!EntityFiles.Value.TryGetValue(table, out var file))
        {
            return null;
        }

        var entity = XDocument.Load(file).Descendants("entity").Single();
        return new SolutionTable(
            table,
            entity.Element("EntitySetName")?.Value ?? string.Empty,
            entity.Descendants("attribute").Select(ReadColumn).ToDictionary(c => c.Name, StringComparer.Ordinal),
            Lookups.Value[table].GroupBy(l => l.Column).ToDictionary(g => g.Key, g => g.First().Lookup with { Targets = g.Select(l => l.Lookup.TargetTable).Distinct().Count() }, StringComparer.Ordinal),
            entity.Descendants("EntityKey").ToDictionary(
                key => Lower(key, "LogicalName"),
                key => (IReadOnlyList<string>)[.. key.Descendants("AttributeName").Select(a => a.Value.ToLowerInvariant())],
                StringComparer.Ordinal));
    }

    private static SolutionColumn ReadColumn(XElement attribute) => new(
        Lower(attribute, "LogicalName"),
        Lower(attribute, "Type"),
        attribute.Element("IsSecured")?.Value == "1",
        attribute.Element("ValidForCreateApi")?.Value != "0",
        attribute.Element("ValidForUpdateApi")?.Value != "0",
        attribute.Descendants("status").ToDictionary(s => (int)s.Attribute("value")!, s => (int)s.Attribute("state")!),
        attribute.Descendants("option").Select(o => (string)o.Attribute("value")!).ToHashSet(StringComparer.Ordinal));

    private static string Lower(XElement element, string name) => (element.Element(name)?.Value ?? string.Empty).ToLowerInvariant();

    private static string RepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (Directory.Exists(Path.Combine(folder.FullName, "src", "dataverse", "solutions")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found above the test output folder.");
    }
}
