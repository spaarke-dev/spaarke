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

    /// <summary>The task 004 spike drafts, keyed by their path under <c>drafts/spike/</c> (for example <c>US/US-PAT-OA-FINAL.json</c>, <c>signal-map/US.json</c>).</summary>
    private static Dictionary<string, string> SpikeDrafts() => Files(Path.Combine(DraftsRoot(), "spike"));

    /// <summary>
    /// The task 203 drafts: the drafts root as a content root (<c>catalog/</c>, <c>signal-map/</c>, <c>rules/</c>, <c>_deferred/</c>),
    /// keyed by their path under it; the spike folder is a separate pack.
    /// </summary>
    private static Dictionary<string, string> FullDrafts()
    {
        var root = DraftsRoot();
        var drafts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in new[] { "catalog", "signal-map", "rules", "_deferred" })
        {
            var path = Path.Combine(root, folder);
            if (Directory.Exists(path))
            {
                foreach (var (key, json) in Files(path))
                {
                    drafts[folder + "/" + key] = json;
                }
            }
        }

        return drafts;
    }

    private static Dictionary<string, string> Files(string folder) =>
        Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(folder, file).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);

    private static IReadOnlyList<string> Validate(string path, string json) => DraftValidation.Errors([KeyValuePair.Create(path, json)]);

    private static string Draft(string relative) => SpikeDrafts()[relative];

    [Fact]
    public void EveryCommittedSpikeDraft_Validates()
    {
        var drafts = SpikeDrafts();

        drafts.Should().HaveCountGreaterThanOrEqualTo(11, "task 004 wrote ten rule drafts and the US signal map");
        DraftValidation.Errors(drafts).Should().BeEmpty();
    }

    [Fact]
    public void EveryCommittedFullMigrationDraft_ValidatesAgainstTheDraftCatalog()
    {
        var drafts = FullDrafts();

        drafts.Keys.Should().Contain("catalog/GENERIC.json");
        drafts.Keys.Should().Contain(k => k.StartsWith("rules/", StringComparison.Ordinal));
        DraftValidation.Errors(drafts).Should().BeEmpty();
    }

    [Fact]
    public void EveryCommittedFullMigrationRule_IsAMigratedDraftThatNamesItsLegacyRules()
    {
        foreach (var (path, json) in FullDrafts().Where(d => d.Key.StartsWith("rules/", StringComparison.Ordinal) || (d.Key.StartsWith("_deferred/", StringComparison.Ordinal) && !d.Key.Contains("/signal-map/", StringComparison.Ordinal))))
        {
            var rule = JsonNode.Parse(json)!;
            rule["assurance"]!.GetValue<string>().Should().Be("migrated-draft", path);
            rule["migratedFrom"]!.AsArray().Should().NotBeEmpty(path);
        }
    }

    [Fact]
    public void AFullTreeRuleWithAnUnknownTaskType_IsRejectedAgainstTheDraftCatalog()
    {
        var drafts = FullDrafts();
        var (path, json) = drafts.First(d => d.Key.StartsWith("rules/", StringComparison.Ordinal) && d.Value.Contains("\"DeadlineFamily\"", StringComparison.Ordinal));
        var rule = JsonNode.Parse(json)!;
        rule["members"]![0]!["taskType"] = "TASK.NOT_IN_THE_CATALOG";
        drafts[path] = rule.ToJsonString();

        DraftValidation.Errors(drafts).Should().Contain(e => e.StartsWith(path, StringComparison.Ordinal));
    }

    [Fact]
    public void AMigratedRuleWithoutMigratedFrom_IsRejected()
    {
        var rule = JsonNode.Parse(Draft("US/US-PAT-OA-FINAL.json"))!.AsObject();
        rule.Remove("migratedFrom");

        Validate("US/US-PAT-OA-FINAL.json", rule.ToJsonString()).Should().NotBeEmpty();
    }

    [Fact]
    public void ADraftTheValidatorAcceptsButTheModelCannotParse_IsAnErrorNotSkipped()
    {
        // Fail closed (review wave 3b, K3): the migration invariants are checked on the parsed rule, so a draft that does not parse
        // may not pass unchecked.
        var drafts = new[] { KeyValuePair.Create("US/US-PAT-OA-FINAL.json", Draft("US/US-PAT-OA-FINAL.json")) };

        DraftValidation.Errors(drafts).Should().BeEmpty();
        DraftValidation.Errors(drafts, _ => null).Should().ContainSingle(e => e.Contains("[migration]") && e.Contains("does not parse"));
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
