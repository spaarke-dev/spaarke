using System.Text.Json.Nodes;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Model;
using Spaarke.Rules.Validation;
using Xunit;

namespace Spaarke.Rules.Tests.Validation;

/// <summary>
/// The content-release checks (RV110..RV114; the per-code must-fire and must-not-fire cases are in <see cref="ReleaseCases"/>), and
/// the CM-2 hand-off of task 115: the draft US signal map has ten known duplicate signals, and the validator finds exactly those.
/// </summary>
public class ContentReleaseValidatorTests
{
    /// <summary>The later entry of each duplicate pair of the draft US map (notes/task-115-signal-map-resolver.md, finding 3).</summary>
    private static readonly string[] ExpectedLaterEntries =
    [
        "US-0011", "US-0013", "US-0024", "US-0035", "US-0051", "US-0063", "US-0257", "US-0329", "US-0337", "US-0373",
    ];

    private static string DraftUsMapPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "content", "docketing", "drafts", "spike", "signal-map", "US.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("content/docketing/drafts/spike/signal-map/US.json was not found above " + AppContext.BaseDirectory);
    }

    private static RuleValidationReport CheckDraftUsMap()
    {
        var map = JsonNode.Parse(File.ReadAllText(DraftUsMapPath()))!;
        var catalog = ReleaseCases.CatalogFor(map);
        return ContentReleaseValidator.CheckSignalMap(catalog, ReleaseCases.LoadMap(map), "US.json");
    }

    [Fact(DisplayName = "405t: CheckRelease asks the rule validator for each rule, then the catalog and signal-map checks, and names the file of each finding")]
    public void CheckReleaseIsEveryCheck()
    {
        var good = ValidatorTestSupport.Example("rule.valid.watch.json");
        var references = ReferenceFixtures.For(good, []);
        var uncited = good.DeepClone().AsObject();
        uncited["sources"] = new JsonArray();
        var map = JsonNode.Parse(File.ReadAllText(RuleTestContent.ExamplePath("signal-map.valid.us-pat.json")))!;
        CatalogSource[] rules = [new("a.json", good.ToJsonString()), new("b.json", uncited.ToJsonString()), new("c.json", "{}")];

        var report = ContentReleaseValidator.CheckRelease(rules, references.Context(RuleValidationStage.Publish), [new("map.json", ReleaseCases.LoadMap(map))]);

        Assert.Equal([DiagnosticCodes.SourcesMissing], report.Diagnostics.Where(d => d.Source == "b.json").Select(d => d.Code));
        Assert.Equal([DiagnosticCodes.SchemaViolation], report.Diagnostics.Where(d => d.Source == "c.json").Select(d => d.Code));
        Assert.Contains(report.Diagnostics, d => d.Source == "map.json" && d.Code == DiagnosticCodes.SignalMapUnknownActionType);
        Assert.DoesNotContain(report.Diagnostics, d => d.Source == "a.json");
        var sameCode = ReleaseCases.LoadCatalog(ReleaseCases.CatalogJson("PAT.SAME.CODE", "PAT.SAME.CODE"));
        Assert.Equal(
            [DiagnosticCodes.CodeUsedAsActionAndTask],
            ContentReleaseValidator.CheckRelease([], new RuleValidationContext { Catalog = sameCode }, []).Diagnostics.Select(d => d.Code));
    }

    [Fact(DisplayName = "405t: the draft and citation findings are RV026 on a migrated or Helios draft, and no other code or tier")]
    public void DraftCitationFindings()
    {
        var found = DiagnosticCodes.All
            .SelectMany(c => new ContentAssurance?[] { null, ContentAssurance.MigratedDraft, ContentAssurance.HeliosDraft, ContentAssurance.AuthoredDraft }, (c, tier) => (c.Code, Tier: tier))
            .Where(x => DiagnosticCodes.IsDraftCitationFinding(x.Code, x.Tier));

        Assert.Equal([("RV026", ContentAssurance.MigratedDraft), ("RV026", ContentAssurance.HeliosDraft)], found.Select(x => (x.Code, x.Tier!.Value)));
    }

    [Fact(DisplayName = "The draft US signal map: exactly the ten duplicate signals of task 115 are flagged, and nothing else is a conflict")]
    public void DraftUsMapDuplicatesAreFoundExactly()
    {
        var report = CheckDraftUsMap();

        var flagged = report.Diagnostics
            .Where(d => d.Code is DiagnosticCodes.SignalMapConflict or DiagnosticCodes.SignalMapDuplicate)
            .Select(d => d.Value!)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(ExpectedLaterEntries.Order(StringComparer.Ordinal), flagged);
    }

    [Fact(DisplayName = "The draft US signal map: the ten duplicates map to different Action types, so they are errors")]
    public void DraftUsMapDuplicatesAreErrors()
    {
        var report = CheckDraftUsMap();

        Assert.Equal(ExpectedLaterEntries.Length, report.Of(DiagnosticCodes.SignalMapConflict).Count());
        Assert.All(report.Of(DiagnosticCodes.SignalMapConflict), d =>
        {
            Assert.Equal(ContentSeverity.Error, d.Severity);
            Assert.Equal("US.json", d.Source);
            Assert.StartsWith("/entries/", d.Pointer, StringComparison.Ordinal);
        });
    }

    [Fact(DisplayName = "Phrase entries are compared with case and spacing folded; exact entries are not")]
    public void PhraseSignalsFoldCaseAndSpacing()
    {
        var map = ValidatorTestSupport.Example("signal-map.valid.us-pat.json");
        var catalog = ReleaseCases.CatalogFor(map);
        var phrase = map["entries"]![3]!.DeepClone().AsObject();
        phrase["id"] = "US-PAT-0099";
        phrase["value"] = "  NOTICE of   allowance and fee(s) DUE ";
        phrase["actionTypeCode"] = "US.PAT.OA.FINAL.MAILED";
        map["entries"]!.AsArray().Add(phrase);

        var folded = ContentReleaseValidator.CheckSignalMap(catalog, ReleaseCases.LoadMap(map));

        Assert.True(folded.Has(DiagnosticCodes.SignalMapConflict));

        var exact = map["entries"]![0]!.DeepClone().AsObject();
        exact["id"] = "US-PAT-0098";
        exact["value"] = "ctnf";
        exact["actionTypeCode"] = "US.PAT.OA.FINAL.MAILED";
        map["entries"]!.AsArray().Add(exact);
        var both = ContentReleaseValidator.CheckSignalMap(catalog, ReleaseCases.LoadMap(map));

        Assert.Single(both.Of(DiagnosticCodes.SignalMapConflict));
    }
}
