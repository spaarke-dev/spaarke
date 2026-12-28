using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Xunit;
using Xunit.Abstractions;
using static Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice.OfficeNoticeTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;

/// <summary>
/// spaarke-rules-engine-r1 task 505 (FR-31) against the task 012 labelled synthetic corpus: 144 positives (18 Action types x 8) and 40
/// negatives. The corpus holds the expected answer of every item; these tests are a golden over the detector, not a copy of it. The corpus is
/// synthetic and narrow (two paragraph templates and a paraphrase per type), so every figure here is a floor for clean input, not a production
/// threshold (U-11): task 509 calibrates on redacted real mail.
/// </summary>
public sealed class OfficeNoticeCorpusTests
{
    private readonly ITestOutputHelper _output;

    public OfficeNoticeCorpusTests(ITestOutputHelper output) => _output = output;

    /// <summary>The corpus Action type code to the catalog's (task 209 <c>corpus-expectations.json</c>); null where the catalog has no such Action.</summary>
    private static Dictionary<string, string?> Translation()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "tests/fixtures/docketing/signals/email/corpus-expectations.json")));
        return document.RootElement.GetProperty("actionTypes").EnumerateArray()
            .ToDictionary(e => e.GetProperty("corpusCode").GetString()!, e => e.GetProperty("catalogCode").GetString(), StringComparer.Ordinal);
    }

    /// <summary>Whether the map, asked with the labelled code or title signals and IP type of a positive, places it on its (translated) Action type.</summary>
    private static bool MapPlacesALabelledSignal(CorpusNotice item, Dictionary<string, string?> translation)
    {
        var expected = translation[item.ActionTypeCode!];
        if (expected is null || !item.Label.TryGetProperty("recognition", out var recognition))
        {
            return false;
        }

        var ipType = item.Label.GetProperty("ipType").GetString() == "TRADEMARK" ? Spaarke.Rules.Model.ContentIpType.Trademark : Spaarke.Rules.Model.ContentIpType.Patent;
        var asOf = new NodaTime.LocalDate(2026, 6, 1);
        foreach (var signal in recognition.GetProperty("signals").EnumerateArray())
        {
            var value = signal.GetProperty("value").GetString();
            var input = signal.GetProperty("kind").GetString() switch
            {
                "ifwDocumentCode" => new Spaarke.Rules.SignalMap.SignalInput("US", asOf, IpType: ipType, Code: value, CodeKind: Spaarke.Rules.Model.SignalMapKind.IfwDocumentCode),
                "titlePhrase" => new Spaarke.Rules.SignalMap.SignalInput("US", asOf, IpType: ipType, Title: value, TemplateFingerprint: value),
                _ => null,
            };
            if (input is not null && Resolver.Resolve(input) is { IsResolved: true, IsAmbiguous: false } resolution && resolution.ActionTypeCode == expected)
            {
                return true;
            }
        }

        return false;
    }

    private static OfficeNoticeRecognition Recognise(CorpusNotice item) =>
        Detector().Recognise(item.Message, Resolver);

    [Fact(DisplayName = "FR-31 / 012: the corpus is the 184 items the notes describe (144 positives, 40 negatives)")]
    public void TheCorpusIsWhatTheNotesSay()
    {
        Corpus.Count.Should().Be(184);
        Corpus.Count(c => c.IsPositive).Should().Be(144);
        Corpus.Count(c => !c.IsPositive).Should().Be(40);
    }

    [Fact(DisplayName = "FR-31 / 012: every negative is not detected as an office notice (placed or unclassified)")]
    public void NoNegativeIsDetectedAsAnOfficeNotice()
    {
        var wrong = Corpus.Where(c => !c.IsPositive)
            .Select(c => (Item: c, Result: Recognise(c)))
            .Where(r => r.Result.Kind is OfficeNoticeKind.OfficeNotice
                or OfficeNoticeKind.OfficeNoticeUnclassified)
            .Select(r => r.Item.Id + " (" + r.Item.Folder + ") -> " + r.Result.Kind + " " + r.Result.Code)
            .ToList();

        wrong.Should().BeEmpty();
    }

    [Fact(DisplayName = "FR-31 / 012: associate reports and client instructions are routed to the intake harness with the right request type; marketing, other courts and look-alikes are left alone")]
    public void NegativesAreRoutedAsLabelled()
    {
        var failures = new List<string>();
        foreach (var item in Corpus.Where(c => !c.IsPositive))
        {
            var category = item.Label.GetProperty("negativeCategory").GetString();
            var result = Recognise(item);
            var expected = category switch
            {
                "associate-report" => DocketIntakeRequestType.IpReport,
                "client-instruction" => DocketIntakeRequestType.IpInstruction,
                _ => (DocketIntakeRequestType?)null,
            };

            if (expected is null)
            {
                if (result.Kind != OfficeNoticeKind.NotOffice)
                {
                    failures.Add(item.Id + " (" + category + ") should be left alone, got " + result.Kind);
                }
            }
            else if (result.Kind != OfficeNoticeKind.RoutedToIntake || result.RequestType != expected)
            {
                failures.Add(item.Id + " (" + category + ") should be routed as " + expected + ", got " + result.Kind + " " + result.RequestType);
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact(DisplayName = "FR-31 / 012: every positive the map can place is placed on its labelled Action type (translated to the catalog); no positive is placed on another")]
    public void PositivesAreNeverPlacedOnTheWrongActionType()
    {
        var translation = Translation();
        var wrong = new List<string>();
        foreach (var item in Corpus.Where(c => c.IsPositive))
        {
            var result = Recognise(item);
            if (result.Kind == OfficeNoticeKind.RoutedToIntake)
            {
                wrong.Add(item.Id + " routed to intake");
            }
            else if (result.Kind == OfficeNoticeKind.OfficeNotice)
            {
                var expected = translation[item.ActionTypeCode!];
                if (expected is null || result.Resolution!.ActionTypeCode != expected || result.Resolution.IsAmbiguous)
                {
                    wrong.Add(item.Id + " placed on " + result.Resolution!.ActionTypeCode + (result.Resolution.IsAmbiguous ? " (ambiguous)" : string.Empty) + ", expected " + (expected ?? "nothing"));
                }
            }
        }

        wrong.Should().BeEmpty();
    }

    [Fact(DisplayName = "FR-31 / 012 / 013: detection precision on the corpus is 100 percent (the 013 rule: no negative and no wrong Action type at the gate), and recall on the signal-placed positives is recorded")]
    public void DetectionPrecisionMeetsTheThresholdAndIsRecorded()
    {
        var translation = Translation();
        var all = Corpus.Select(c => (Item: c, Result: Recognise(c))).ToList();

        // A detection is a notice the detector places or flags as an office notice.
        var detected = all.Where(r => r.Result.Kind is OfficeNoticeKind.OfficeNotice
            or OfficeNoticeKind.OfficeNoticeUnclassified).ToList();
        var truePositives = detected.Count(r => r.Item.IsPositive);
        var precision = (double)truePositives / detected.Count;

        // Of those, the ones placed on an Action type: all correct, or the precision of placement is below the 013 rule.
        var placed = detected.Where(r => r.Result.Kind == OfficeNoticeKind.OfficeNotice).ToList();
        var placedCorrect = placed.Count(r => r.Item.IsPositive && translation[r.Item.ActionTypeCode!] == r.Result.Resolution!.ActionTypeCode);
        var placedPrecision = (double)placedCorrect / placed.Count;

        // Recall over the positives the signal map CAN place: the corpus labels the code and title signals each positive carries, and the map, asked
        // with exactly those labelled signals and the labelled IP type, is the oracle. A positive the map cannot place (a title the map lacks, an
        // Action the catalog lacks, an interpreter-only paraphrase) is a content gap of the map (task 209), not a defect of the detector; it is
        // flagged unclassified for the interpreter and the count of those is recorded below.
        var placeable = all.Where(r => r.Item.IsPositive && MapPlacesALabelledSignal(r.Item, translation)).ToList();
        var recalled = placeable.Count(r => r.Result.Kind == OfficeNoticeKind.OfficeNotice
            && r.Result.Resolution!.ActionTypeCode == translation[r.Item.ActionTypeCode!]);
        var positives = all.Where(r => r.Item.IsPositive).ToList();
        var interpreterOnly = positives.Where(r => r.Item.Expected == "interpreter").ToList();

        _output.WriteLine($"detected {detected.Count} of {all.Count}: {truePositives} positives, {detected.Count - truePositives} negatives; precision {precision:P1}");
        _output.WriteLine($"placed on an Action type {placed.Count}: {placedCorrect} correct; precision of placement {placedPrecision:P1}");
        _output.WriteLine($"placeable positives {placeable.Count}: {recalled} placed correctly; recall {(double)recalled / placeable.Count:P1}");
        _output.WriteLine($"interpreter-only positives {interpreterOnly.Count}: {interpreterOnly.Count(r => r.Result.Kind == OfficeNoticeKind.OfficeNoticeUnclassified)} flagged unclassified (for the interpreter), none placed: {interpreterOnly.Count(r => r.Result.Kind == OfficeNoticeKind.OfficeNotice)}");

        precision.Should().Be(1.0, "task 013's rule is no negative at the gate; a negative detected as an office notice fails it");
        truePositives.Should().Be(positives.Count, "every labelled positive is at least flagged as an office notice (placed, or unclassified for the interpreter): none is silently dropped");
        placedPrecision.Should().Be(1.0, "an Action type is never placed wrongly (a wrong code is worse than a silent miss)");
        ((double)recalled / placeable.Count).Should().BeGreaterThanOrEqualTo(0.95, "recall over the positives a map can place is a floor; a drop means a signal stopped being read");
        interpreterOnly.Count(r => r.Result.Kind == OfficeNoticeKind.OfficeNotice).Should().Be(0, "an interpreter-only notice carries no code and no standard title, so the map must not place it");
    }
}
