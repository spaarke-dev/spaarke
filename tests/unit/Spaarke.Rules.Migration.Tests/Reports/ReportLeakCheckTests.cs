using FluentAssertions;
using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Reports;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Reports;

public class ReportLeakCheckTests
{
    private const string Note = "Applicant must respond within three months of the notification date.";

    private static LegacyRule RuleWith(string? notes = null, string? reference = null, string? link = null, string? versionNotes = null) =>
        new(1, "Activity", 2, 1, [], [], [], [], null, 2, null, true, notes, reference, link, versionNotes);

    private static IEnumerable<KeyValuePair<string, string>> Report(string name, string content) =>
        [new KeyValuePair<string, string>(name, content)];

    // --- must fire -------------------------------------------------------------------------

    [Fact]
    public void Find_WhenAReportStringEqualsARuleNote_ReportsTheReportAndRuleButNotTheText()
    {
        var findings = ReportLeakCheck.Find([RuleWith(notes: Note)], [], Report("vocabulary.json", $"{{\"label\":\"{Note}\"}}"));

        findings.Should().ContainSingle().Which.Should().Be("vocabulary.json: a string equals the Notes of rule 1");
        findings.Should().NotContain(f => f.Contains("three months"));
    }

    [Theory]
    [InlineData("Reference")]
    [InlineData("ReferenceLink")]
    [InlineData("versionNotes")]
    public void Find_ForEachFreeTextColumn_FiresWhenAReportStringEqualsIt(string column)
    {
        const string text = "https://example.test/rules/some-long-reference-value";
        var rule = column switch
        {
            "Reference" => RuleWith(reference: text),
            "ReferenceLink" => RuleWith(link: text),
            _ => RuleWith(versionNotes: text),
        };

        var findings = ReportLeakCheck.Find([rule], [], Report("classification.json", $"{{\"x\":[\"{text}\"]}}"));

        findings.Should().ContainSingle().Which.Should().Contain(column);
    }

    [Fact]
    public void Find_WhenALongNoteIsEmbeddedInAReportString_Fires()
    {
        var findings = ReportLeakCheck.Find([RuleWith(notes: Note)], [], Report("counts.md", $"Rule says: {Note} (copied)"));

        findings.Should().ContainSingle().Which.Should().Contain("contains the Notes of rule 1");
    }

    [Fact]
    public void Find_WhenAReportStringLooksLikeAnEmailAddress_Fires()
    {
        var findings = ReportLeakCheck.Find([], [], Report("vocabulary.json", "{\"label\":\"someone@example.test\"}"));

        findings.Should().ContainSingle().Which.Should().Contain("email");
    }

    [Fact]
    public void Find_IgnoresDifferencesInWhitespaceBetweenTheNoteAndTheReportString()
    {
        var findings = ReportLeakCheck.Find([RuleWith(notes: Note + "\r\n")], [], Report("vocabulary.json", $"{{\"label\":\"{Note.Replace(" ", "  ")}\"}}"));

        findings.Should().ContainSingle();
    }

    // --- must not fire ---------------------------------------------------------------------

    [Fact]
    public void Find_WhenTheNoteRepeatsAVocabularyLabel_DoesNotFire()
    {
        // Task rules often carry the task label as their note; the label belongs in the vocabulary report.
        var findings = ReportLeakCheck.Find([RuleWith(notes: Note)], [Note], Report("vocabulary.json", $"{{\"label\":\"{Note}\"}}"));

        findings.Should().BeEmpty();
    }

    [Fact]
    public void Find_ForShortNotesThatEqualACodeOrWord_DoesNotFire()
    {
        var findings = ReportLeakCheck.Find([RuleWith(notes: "Final", reference: "N/A")], [], Report("classification.json", "{\"stage\":\"Final\",\"x\":\"N/A\"}"));

        findings.Should().BeEmpty();
    }

    [Fact]
    public void Find_ForAReportOfCountsAndCodes_DoesNotFire()
    {
        var report = "{\"schema\":\"x/1\",\"rules\":[{\"id\":1,\"kind\":\"ACT-TASK\",\"j\":[1,2]}]}";

        var findings = ReportLeakCheck.Find([RuleWith(notes: Note, reference: "Some long reference text here")], [], Report("classification.json", report));

        findings.Should().BeEmpty();
    }
}
