using System.Text.Json;
using System.Xml.Linq;
using FluentAssertions;
using Sprk.Bff.Api.Api;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RegardingLookups;

/// <summary>
/// #5206: the client sets and clears a related record only through columns the filing routes accept. Both sides are held to one
/// list, <c>tests/fixtures/regarding-lookups/host-lookups.json</c>: this class holds the server's rule
/// (<see cref="ChildRecordEndpoints.IsFilingColumn"/>) and the SpaarkeMaster solution source to it, and
/// <c>regardingHostLookups.test.ts</c> the client's rule (<c>isFilingKey</c>). Read from the repo (no network).
/// </summary>
public class RegardingLookupListAgreementTests
{
    private sealed record Lookup(string Column, string Table, bool Filing);

    [Fact(DisplayName = "#5206: the filing routes' rule gives the filing columns of the shared list, for every host table")]
    public void TheServerRule_IsTheSharedList()
    {
        var hosts = SharedList();

        hosts.Should().ContainKeys("sprk_event", "sprk_communication", "sprk_todo", "sprk_analysis", "sprk_reportcard");
        foreach (var (host, lookups) in hosts)
        {
            lookups.Where(l => ChildRecordEndpoints.IsFilingColumn(l.Column)).Select(l => l.Column)
                .Should().Equal(lookups.Where(l => l.Filing).Select(l => l.Column), "{0} files only under these", host);
        }
    }

    [Fact(DisplayName = "#5206: the shared list holds every sprk_ lookup of each host table in the solution source")]
    public void TheSharedList_IsTheSolutionSource()
    {
        var source = Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Other", "Relationships");
        var declared = Directory.GetFiles(source, "*.xml")
            .SelectMany(file => XDocument.Load(file).Descendants("EntityRelationship"))
            .Where(r => (string?)r.Element("EntityRelationshipType") == "OneToMany")
            .Select(r => (Host: Text(r, "ReferencingEntityName"), Column: Text(r, "ReferencingAttributeName"), Table: Text(r, "ReferencedEntityName")))
            .Where(r => r.Column.StartsWith("sprk_", StringComparison.Ordinal))
            .ToLookup(r => r.Host, r => (r.Column, r.Table));

        foreach (var (host, lookups) in SharedList())
        {
            lookups.Select(l => (l.Column, l.Table)).Should().BeEquivalentTo(declared[host].Distinct(),
                "a lookup added to or removed from {0} belongs in tests/fixtures/regarding-lookups/host-lookups.json too", host);
        }
    }

    private static string Text(XElement relationship, string name) => ((string?)relationship.Element(name) ?? "").ToLowerInvariant();

    private static Dictionary<string, Lookup[]> SharedList()
    {
        var path = Path.Combine(RepoRoot(), "tests", "fixtures", "regarding-lookups", "host-lookups.json");
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.GetProperty("hosts").Deserialize<Dictionary<string, Lookup[]>>(JsonSerializerOptions.Web)!;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Path.Exists(Path.Combine(dir.FullName, ".git")))
                return dir.FullName;
        }

        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }
}
