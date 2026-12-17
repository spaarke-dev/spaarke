using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ai-platform-consolidation-r1 task 066 (#3661): one PB id names one playbook across every playbook seed file, and one
/// playbook carries one PB id. The two seed sets had drifted apart and reused ids for different playbooks (PB-002 was "Full
/// Contract Analysis" in <c>playbooks.json</c> and "Document Profile" in the provisioning set), which corrupts any inventory
/// keyed by the code, such as the node-engine caller moves of design §5.4.
/// </summary>
/// <remarks>
/// <para><b>Seed files read</b> (repo files, like <see cref="IntakeEngineTimeoutFloorAgreementTests"/>):
/// <c>scripts/seed-data/playbooks.json</c> (<c>playbooks</c> and <c>futurePlaybooks</c>: <c>id</c> + <c>sprk_name</c>; the
/// manifest's source for the script deploy) and <c>scripts/seed-data/ai-content/sprk_analysisplaybook.json</c> (<c>rows</c>:
/// <c>sprk_playbookcode</c> + <c>sprk_name</c>; exported from dev and embedded for the H12a customer-stamp seed). A playbook with
/// no code (a null id) is not keyed and is skipped.</para>
/// <para><b>References read</b>: the <c>playbooks-mvp</c> entry's <c>playbookIds</c> in <c>scripts/seed-data/manifest.yaml</c>,
/// <c>playbookAssociations</c> in <c>scripts/seed-data/output-types.json</c> and the expected list in
/// <c>scripts/seed-data/Verify-Playbooks.ps1</c>. Each must name a seeded id (and, where it names the playbook too, that one).</para>
/// <para><b>Controls</b>: <see cref="Detector_MustFire"/> plants a cross-file duplicate, a playbook with two ids, a duplicate row in
/// one file, a malformed id and two bad references; <see cref="Detector_MustNotFire"/> holds the agreed shape (the same playbook
/// with the same id in both files, uncoded rows). <see cref="TheSeedFilesAreRead"/> keeps the guard from passing on empty input.</para>
/// </remarks>
public class PlaybookSeedIdUniquenessTests
{
    internal sealed record SeedPlaybook(string Source, string? Id, string Name);

    internal sealed record SeedReference(string Source, string Id, string? Name);

    private static readonly Regex IdFormat = new(@"^PB-\d{3}$", RegexOptions.CultureInvariant);

    private static readonly Regex ManifestPlaybookIds = new(
        @"-\s*id:\s*playbooks-mvp\b.*?playbookIds:\s*\[(?<ids>[^\]]*)\]", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex VerifyScriptEntry = new(
        @"@\{\s*Name\s*=\s*""(?<name>[^""]+)""\s*;\s*Id\s*=\s*""(?<id>[^""]+)""\s*\}", RegexOptions.CultureInvariant);

    private static string SeedPath(params string[] parts) =>
        Path.Combine(new[] { SourceScan.RepoRoot, "scripts", "seed-data" }.Concat(parts).ToArray());

    [Fact(DisplayName = "#3661: one PB id names one playbook, and one playbook carries one PB id, across the playbook seed files; every reference resolves")]
    public void OnePlaybookIdNamesOnePlaybook_AcrossTheSeedFiles()
    {
        var problems = Problems(SeededPlaybooks(), References());

        Assert.True(
            problems.Count == 0,
            "The playbook seed files disagree on what a PB id means (#3661). A PB id is the deployed sprk_playbookcode; the "
            + "ai-content set is exported from dev, so align playbooks.json (and its references) with it, or agree a renumbering "
            + "with the owner and customer-provisioning-orchestration-r1 first.\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "#3661: the guard reads both seed sets and the references (not vacuous)")]
    public void TheSeedFilesAreRead()
    {
        var seeded = SeededPlaybooks();

        Assert.True(seeded.Count(p => p.Source == "playbooks.json" && p.Id is not null) >= 5, "playbooks.json: expected at least five coded playbooks");
        Assert.True(seeded.Count(p => p.Source == "ai-content/sprk_analysisplaybook.json" && p.Id is not null) >= 5, "ai-content: expected at least five coded playbooks");
        Assert.Contains(References(), r => r.Source == "manifest.yaml");
        Assert.Contains(References(), r => r.Source == "output-types.json");
        Assert.Contains(References(), r => r.Source == "Verify-Playbooks.ps1");
    }

    [Fact(DisplayName = "#3661: control — a cross-file duplicate, a playbook with two ids, a duplicate row, a malformed id and bad references are found")]
    public void Detector_MustFire()
    {
        var problems = Problems(
            new[]
            {
                new SeedPlaybook("a.json", "PB-002", "Document Profile"),
                new SeedPlaybook("b.json", "PB-002", "Full Contract Analysis"), // one id, two playbooks (the #3661 shape)
                new SeedPlaybook("a.json", "PB-004", "Risk Scan"),
                new SeedPlaybook("b.json", "PB-007", "Risk Scan"),              // one playbook, two ids
                new SeedPlaybook("a.json", "PB-009", "Summary"),
                new SeedPlaybook("a.json", "PB-009", "Summary"),                // the same row twice in one file
                new SeedPlaybook("b.json", "PB-12", "Malformed"),               // not PB-nnn
            },
            new[]
            {
                new SeedReference("manifest.yaml", "PB-099", null),                   // names no seeded playbook
                new SeedReference("output-types.json", "PB-004", "Document Profile"), // names the wrong playbook
            });

        Assert.Contains(problems, p => p.StartsWith("PB-002 names 2 playbooks", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("'Risk Scan' carries 2 ids", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("a.json: PB-009 appears 2 times", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("b.json: 'PB-12' is not a PB-nnn id", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("manifest.yaml: PB-099 names no seeded playbook", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("output-types.json: PB-004 is 'Risk Scan', not 'Document Profile'", StringComparison.Ordinal));
        Assert.Equal(6, problems.Count);
    }

    [Fact(DisplayName = "#3661: control — the same playbook with the same id in both files, uncoded rows and good references are not flagged")]
    public void Detector_MustNotFire()
    {
        var problems = Problems(
            new[]
            {
                new SeedPlaybook("a.json", "PB-002", "Document Profile"),
                new SeedPlaybook("b.json", "PB-002", "Document Profile"),
                new SeedPlaybook("b.json", "PB-004", "Full Contract Analysis"),
                new SeedPlaybook("a.json", null, "NDA Review"),
                new SeedPlaybook("b.json", null, "matter-health-single"),
                new SeedPlaybook("b.json", null, "predict-matter-cost@v1"),
            },
            new[]
            {
                new SeedReference("manifest.yaml", "PB-004", null),
                new SeedReference("output-types.json", "PB-002", "Document Profile"),
            });

        Assert.Empty(problems);
    }

    // =============================================================================================

    /// <summary>The rule, over any input: the real seeds above and the controls.</summary>
    internal static List<string> Problems(IEnumerable<SeedPlaybook> playbooks, IEnumerable<SeedReference> references)
    {
        var problems = new List<string>();
        var coded = playbooks.Where(p => p.Id is not null).Select(p => p with { Id = p.Id!.Trim(), Name = p.Name.Trim() }).ToList();

        problems.AddRange(coded
            .Where(p => !IdFormat.IsMatch(p.Id!))
            .Select(p => $"{p.Source}: '{p.Id}' is not a PB-nnn id ({p.Name})"));

        problems.AddRange(coded
            .GroupBy(p => (p.Source, p.Id))
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Source}: {g.Key.Id} appears {g.Count()} times"));

        problems.AddRange(coded
            .GroupBy(p => p.Id!, StringComparer.Ordinal)
            .Select(g => (Id: g.Key, Names: g.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), Rows: g.ToList()))
            .Where(g => g.Names.Count > 1)
            .Select(g => $"{g.Id} names {g.Names.Count} playbooks: " + string.Join("; ", g.Rows.Select(r => $"'{r.Name}' ({r.Source})"))));

        problems.AddRange(coded
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Ids: g.Select(p => p.Id!).Distinct(StringComparer.Ordinal).ToList(), Rows: g.ToList()))
            .Where(g => g.Ids.Count > 1)
            .Select(g => $"'{g.Name}' carries {g.Ids.Count} ids: " + string.Join("; ", g.Rows.Select(r => $"{r.Id} ({r.Source})"))));

        var namesById = coded
            .GroupBy(p => p.Id!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);
        foreach (var reference in references)
        {
            if (!namesById.TryGetValue(reference.Id.Trim(), out var seededName))
            {
                problems.Add($"{reference.Source}: {reference.Id} names no seeded playbook");
            }
            else if (reference.Name is not null && !string.Equals(reference.Name.Trim(), seededName, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{reference.Source}: {reference.Id} is '{seededName}', not '{reference.Name}'");
            }
        }

        return problems;
    }

    private static List<SeedPlaybook> SeededPlaybooks()
    {
        var seeded = new List<SeedPlaybook>();

        using (var mvp = JsonDocument.Parse(File.ReadAllText(SeedPath("playbooks.json"))))
        {
            foreach (var section in new[] { "playbooks", "futurePlaybooks" })
            {
                if (!mvp.RootElement.TryGetProperty(section, out var list))
                {
                    continue;
                }

                foreach (var playbook in list.EnumerateArray())
                {
                    seeded.Add(new SeedPlaybook("playbooks.json", StringOrNull(playbook, "id"), playbook.GetProperty("sprk_name").GetString()!));
                }
            }
        }

        using (var stamp = JsonDocument.Parse(File.ReadAllText(SeedPath("ai-content", "sprk_analysisplaybook.json"))))
        {
            foreach (var row in stamp.RootElement.GetProperty("rows").EnumerateArray())
            {
                seeded.Add(new SeedPlaybook(
                    "ai-content/sprk_analysisplaybook.json", StringOrNull(row, "sprk_playbookcode"), row.GetProperty("sprk_name").GetString()!));
            }
        }

        return seeded;
    }

    private static List<SeedReference> References()
    {
        var references = new List<SeedReference>();

        var manifest = ManifestPlaybookIds.Match(File.ReadAllText(SeedPath("manifest.yaml")));
        Assert.True(manifest.Success, "manifest.yaml: the playbooks-mvp entry's playbookIds list was not found");
        references.AddRange(manifest.Groups["ids"].Value
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(id => new SeedReference("manifest.yaml", id, null)));

        using (var outputTypes = JsonDocument.Parse(File.ReadAllText(SeedPath("output-types.json"))))
        {
            if (outputTypes.RootElement.TryGetProperty("playbookAssociations", out var associations))
            {
                references.AddRange(associations.EnumerateArray().Select(a => new SeedReference(
                    "output-types.json", a.GetProperty("playbookId").GetString()!, StringOrNull(a, "playbookName"))));
            }
        }

        references.AddRange(VerifyScriptEntry.Matches(File.ReadAllText(SeedPath("Verify-Playbooks.ps1")))
            .Select(m => new SeedReference("Verify-Playbooks.ps1", m.Groups["id"].Value, m.Groups["name"].Value)));

        return references;
    }

    private static string? StringOrNull(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
