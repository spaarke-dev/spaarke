using System.Text.Json.Nodes;
using Spaarke.Rules.Model;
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
