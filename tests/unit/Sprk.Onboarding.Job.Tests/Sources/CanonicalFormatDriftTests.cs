using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources.Canonical;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>
/// The committed canonical format equals a fresh generation from the table descriptors (spec FR-12: a CI check fails on drift). With
/// <c>ONBOARDING_REGENERATE_CANONICAL_FORMAT=1</c> the tests write the two files and then pass.
/// </summary>
public class CanonicalFormatDriftTests
{
    private const string DocumentPath = "docs/data-model/onboarding-canonical-import-format.md";
    private const string SchemaPath = "src/server/services/Sprk.Onboarding.Job/Sources/Canonical/canonical-manifest.schema.json";

    private static readonly TableDescriptorRegistry Tables = new(TableDescriptorFile.Embedded(), RecordInvariants.Entries);

    [Fact]
    public void CommittedDocument_EqualsAFreshGeneration() =>
        DifferingSections(CanonicalFormatGenerator.Document(Tables), Committed(DocumentPath, CanonicalFormatGenerator.Document(Tables)))
            .Should().BeEmpty($"{DocumentPath} is generated; set {CanonicalFormatGenerator.RegenerateVariable}=1 and run this test");

    [Fact]
    public void CommittedSchema_EqualsAFreshGeneration() =>
        Committed(SchemaPath, CanonicalFormatGenerator.Schema(Tables)).Should().Be(
            CanonicalFormatGenerator.Schema(Tables), $"{SchemaPath} is generated; set {CanonicalFormatGenerator.RegenerateVariable}=1 and run this test");

    [Fact]
    public void DescriptorColumnAddedWithoutRegenerating_DiffersAndNamesTheTable()
    {
        var files = TableDescriptorFile.Embedded().Select(file =>
        {
            var json = JsonNode.Parse(file.Json)!;
            if (json["table"]!.GetValue<string>() == "sprk_matter")
            {
                json["columns"]!.AsArray().Add("sprk_addedlater");
            }

            return file with { Json = json.ToJsonString() };
        });
        var changed = new TableDescriptorRegistry(files, RecordInvariants.Entries);

        DifferingSections(CanonicalFormatGenerator.Document(changed), Committed(DocumentPath, null))
            .Should().Equal("Table `sprk_matter`");
    }

    /// <summary>The titles of the <c>##</c> sections that are not the same in both; the text before the first one is "header".</summary>
    private static IReadOnlyList<string> DifferingSections(string generated, string committed)
    {
        static Dictionary<string, string> Sections(string document) => document.Split("\n## ")
            .Select((section, index) => (Title: index == 0 ? "header" : section[..section.IndexOf('\n')], Text: section.TrimEnd('\n')))
            .ToDictionary(s => s.Title, s => s.Text, StringComparer.Ordinal);

        var (now, then) = (Sections(generated), Sections(committed));
        return [.. now.Keys.Union(then.Keys).Where(title => now.GetValueOrDefault(title) != then.GetValueOrDefault(title))];
    }

    /// <summary>The committed file with LF line ends (Git may check it out either way), written first when regeneration is asked for.</summary>
    private static string Committed(string path, string? regenerated)
    {
        var file = Path.Combine(RepoRoot(), path);
        if (regenerated is not null && Environment.GetEnvironmentVariable(CanonicalFormatGenerator.RegenerateVariable) == "1")
        {
            File.WriteAllText(file, regenerated);
        }

        return File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (Directory.Exists(Path.Combine(folder.FullName, "src", "server", "services")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found above the test output folder.");
    }
}
