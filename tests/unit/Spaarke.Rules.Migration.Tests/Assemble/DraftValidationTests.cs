using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Migration.Assemble;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Assemble;

/// <summary>
/// The repeatable draft schema check (task 004 hand-off, task 005): every committed migration draft under
/// <c>content/docketing/drafts/</c> passes the core's content validator and the migration invariants, and copies broken in one way
/// each are rejected (must-fire controls: the three task 004 ran with Ajv, plus the two migration invariants).
/// </summary>
public class DraftValidationTests
{
    private static string DraftsRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "content", "docketing", "drafts");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("content/docketing/drafts was not found above the test output folder.");
    }

    /// <summary>Every committed draft, keyed by its path under its pack folder (for example <c>US/US-PAT-OA-FINAL.json</c>, <c>signal-map/US.json</c>).</summary>
    private static Dictionary<string, string> CommittedDrafts()
    {
        var root = DraftsRoot();
        var drafts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pack in Directory.GetDirectories(root))
        {
            foreach (var file in Directory.GetFiles(pack, "*.json", SearchOption.AllDirectories))
            {
                var key = Path.GetFileName(pack) + "|" + Path.GetRelativePath(pack, file).Replace('\\', '/');
                drafts[key] = File.ReadAllText(file);
            }
        }

        return drafts;
    }

    private static IReadOnlyList<string> Validate(string path, string json) => DraftValidation.Errors([KeyValuePair.Create(path, json)]);

    private static string Draft(string relative) => CommittedDrafts()["spike|" + relative];

    [Fact]
    public void EveryCommittedDraft_Validates()
    {
        var drafts = CommittedDrafts();

        drafts.Should().HaveCountGreaterThanOrEqualTo(11, "task 004 wrote ten rule drafts and the US signal map");
        var errors = DraftValidation.Errors(drafts.Select(d => KeyValuePair.Create(d.Key[(d.Key.IndexOf('|') + 1)..], d.Value)));
        errors.Should().BeEmpty();
    }

    [Fact]
    public void ARuleDraftMarkedVerified_IsRejected()
    {
        var rule = JsonNode.Parse(Draft("US/US-PAT-OA-FINAL.json"))!;
        rule["assurance"] = "verified";

        Validate("US/US-PAT-OA-FINAL.json", rule.ToJsonString()).Should().NotBeEmpty();
    }

    [Fact]
    public void AnInferredGroupThatClosesAutomatically_IsRejected()
    {
        var rule = JsonNode.Parse(Draft("US/US-PAT-OA-NONFINAL.json"))!;
        var group = rule["closureGroups"]!.AsArray().First(g => g!["inferred"] is not null)!;
        group["closeGate"] = "Auto";

        Validate("US/US-PAT-OA-NONFINAL.json", rule.ToJsonString()).Should().NotBeEmpty();
    }

    [Fact]
    public void AGroupNotMarkedInferredThatClosesAutomatically_IsRejectedByTheMigrationInvariant()
    {
        // The schema allows Auto on a group that is not inferred; a migrated group is inferred from legacy rows whatever its flag says.
        var rule = JsonNode.Parse(Draft("US/US-PAT-OA-NONFINAL.json"))!;
        var group = rule["closureGroups"]!.AsArray().First(g => g!["inferred"] is not null)!.AsObject();
        group.Remove("inferred");
        group.Remove("reviewed");
        group["closeGate"] = "Auto";

        Validate("US/US-PAT-OA-NONFINAL.json", rule.ToJsonString()).Should().ContainSingle(e => e.Contains("[migration]") && e.Contains("closeGate"));
    }

    [Fact]
    public void ANonCanonicalPeriod_IsRejected()
    {
        var text = Draft("US/US-PAT-OA-FINAL.json");
        text.Should().Contain("\"P3M\"");

        Validate("US/US-PAT-OA-FINAL.json", text.Replace("\"P3M\"", "\"P13M\"", StringComparison.Ordinal)).Should().NotBeEmpty();
    }

    [Fact]
    public void ASignalMapThatIsNotAMigratedDraft_IsRejected()
    {
        var map = JsonNode.Parse(Draft("signal-map/US.json"))!;
        map["assurance"] = "authored-draft";

        Validate("signal-map/US.json", map.ToJsonString()).Should().NotBeEmpty();
    }

    [Fact]
    public void ADraftThatIsNotJson_IsRejectedNotThrown()
    {
        Validate("US/broken.json", "{ not json").Should().NotBeEmpty();
        Validate("signal-map/broken.json", "{ not json").Should().NotBeEmpty();
    }
}
