using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Office;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SpeUploadPaths;

/// <summary>
/// spaarkeai-word-add-in-r1 task 146: the document name of an attachment (<see cref="SpeUploadPath.AttachmentDocumentName"/>) takes
/// the " (n)" its stored file got from <see cref="SpeUploadPath.UniqueFileName"/> — one decision, never a second count — and the
/// one saved-name rule (<see cref="EmailAttachmentAddPlanner.AttachmentNameOf"/>, <see cref="EmailAttachmentAddPlanner.SavedNamesOf"/>)
/// reads such a document back under the attachment's own name, while every row of another shape answers as before.
/// </summary>
[Trait("status", "task-146-word-add-in-r1")]
public class SpeUploadPathAttachmentDocumentNameTests
{
    [Fact]
    public void AttachmentDocumentName_RepeatedNames_TakeTheStoredSuffix_OnTheOwnUnsanitizedName()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var own = new[] { "Q3: results.pdf", "Q3: results.pdf", "q3: RESULTS.pdf" };

        own.Select(name => SpeUploadPath.AttachmentDocumentName(
                name, SpeUploadPath.UniqueFileName(SpeUploadPath.SanitizeFileName(name), used), ownNameRepeats: true))
            .Should().Equal(new[] { "Q3: results.pdf", "Q3: results (2).pdf", "q3: RESULTS (3).pdf" },
                "the stored names are 'Q3 results.pdf', '… (2).pdf', '… (3).pdf'; the document keeps its own spelling and characters");
    }

    [Fact]
    public void AttachmentDocumentName_ANameThatDoesNotRepeat_KeepsItsOwnName_EvenWhenItsStoredNameIsSuffixed()
    {
        SpeUploadPath.AttachmentDocumentName("a?.pdf", "a (2).pdf", ownNameRepeats: false).Should().Be("a?.pdf");
        SpeUploadPath.AttachmentDocumentName("report.pdf", "report.pdf", ownNameRepeats: true).Should().Be("report.pdf",
            "the first of a repeated name is stored unsuffixed, so its document keeps the plain name");
    }

    [Theory]
    [InlineData("notes", "notes (2)", "notes (2)")]
    [InlineData("a/b.pdf", "ab (2).pdf", "a/b (2).pdf")]
    [InlineData("v1.2/draft", "v1 (3).2draft", "v1.2/draft (3)")]
    [InlineData("archive.tar.gz", "archive.tar (2).gz", "archive.tar (2).gz")]
    [InlineData(".pdf", "(2).pdf", "(2).pdf")]                       // review K1: an empty stem gets no leading space
    public void AttachmentDocumentName_PlacesTheSuffixBeforeTheExtension_OverTheWholeRawName(string own, string stored, string expected) =>
        SpeUploadPath.AttachmentDocumentName(own, stored, ownNameRepeats: true).Should().Be(expected);

    [Theory]
    [InlineData("exhibit1 (2).pdf", "exhibit1.pdf", true)]
    [InlineData("exhibit1 (12).pdf", "exhibit1.pdf", true)]
    [InlineData("notes (2)", "notes", true)]
    [InlineData("(2).pdf", ".pdf", true)]                         // review K1: the empty-stem shape
    [InlineData("exhibit1.pdf", "exhibit1.pdf", false)]            // legacy: both equal
    [InlineData("exhibit1 (1).pdf", "exhibit1.pdf", false)]        // UniqueFileName never writes 1
    [InlineData("exhibit1 (02).pdf", "exhibit1.pdf", false)]       // nor a leading zero
    [InlineData("exhibit1 (x).pdf", "exhibit1.pdf", false)]
    [InlineData("Exhibit1 (2).pdf", "exhibit1.pdf", false)]        // written from one value: ordinal
    [InlineData("exhibit1.pdf", "exhibit1_3f9a2c1b.pdf", false)]   // the pane's save-one row (task 143)
    [InlineData("exhibit1 (2).pdf", null, false)]
    [InlineData(null, "exhibit1.pdf", false)]
    public void IsRepeatSuffixedName_MatchesOnlyTheShapeThisTaskWrites(string? documentName, string? fileName, bool expected) =>
        SpeUploadPath.IsRepeatSuffixedName(documentName, fileName).Should().Be(expected);

    [Theory]
    [InlineData("exhibit1 (2).pdf", "exhibit1.pdf", "exhibit1.pdf")]          // task 146's repeat: the own name
    [InlineData("exhibit1.pdf", "exhibit1.pdf", "exhibit1.pdf")]              // legacy
    [InlineData("report (2).pdf", "report (2).pdf", "report (2).pdf")]        // an attachment really named so
    [InlineData("exhibit1.pdf", "exhibit1_3f9a2c1b.pdf", "exhibit1.pdf")]     // the pane's save-one row: unchanged
    [InlineData("Settlement.pdf", "report.pdf", "Settlement.pdf")]            // any other document name: unchanged
    [InlineData("", "report.pdf", "report.pdf")]                              // no document name: the file name
    [InlineData("", null, null)]
    public void AttachmentNameOf_KeysEachRowOnItsAttachmentName(string documentName, string? fileName, string? expected) =>
        EmailAttachmentAddPlanner.AttachmentNameOf(Row(documentName, fileName)).Should().Be(expected);

    [Fact]
    public void AttachmentNameOf_ADocumentNameTruncatedToTwoHundredCharacters_IsKeyedOnTheFullFileName()
    {
        // Review F1-b (pre-existing since task 145): an own name over 200 characters is stored truncated in sprk_documentname and
        // whole in sprk_filename; the count must go under the attachment's own name.
        var own = new string('x', 246) + ".pdf";

        EmailAttachmentAddPlanner.AttachmentNameOf(Row(own[..200], own)).Should().Be(own);
        EmailAttachmentAddPlanner.AttachmentNameOf(Row(own[..199], own)).Should().Be(own[..199], "only exactly the first 200");
        EmailAttachmentAddPlanner.AttachmentNameOf(Row(new string('y', 200), own)).Should().Be(new string('y', 200));
    }

    [Fact]
    public void AttachmentDocumentName_WhenTheSuffixedNamePassesTheLimit_ReturnsTheOwnName()
    {
        var own = new string('e', 194) + ".pdf";

        SpeUploadPath.AttachmentDocumentName(own, new string('e', 194) + " (2).pdf", ownNameRepeats: true, maxLength: 200)
            .Should().Be(own, "198 + \" (2)\" is 202 characters: truncating would cut the suffix");
        SpeUploadPath.AttachmentDocumentName("e.pdf", "e (2).pdf", ownNameRepeats: true, maxLength: 200).Should().Be("e (2).pdf");
    }

    [Fact]
    public void UniqueFileName_Candidates_AreStableUnderTheSanitizer_SoNoTwoStoredPathsCollide()
    {
        // Review K1: an empty stem gave " (2).pdf", which the sanitizer trims to "(2).pdf" — the name of a real attachment.
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var stored = new[] { ".pdf", ".pdf", "(2).pdf", ".pdf" }
            .Select(name => SpeUploadPath.UniqueFileName(SpeUploadPath.SanitizeFileName(name), used))
            .ToList();

        stored.Should().OnlyContain(name => SpeUploadPath.SanitizeFileName(name, 0, SpeUploadPath.DefaultFallback) == name,
            "the upload re-sanitizes the stored name; it must not change");
        stored.Select(name => SpeUploadPath.SanitizeFileName(name, 0, SpeUploadPath.DefaultFallback))
            .Should().OnlyHaveUniqueItems("every attachment keeps its own stored file");
    }

    [Fact]
    public void IsAlreadySaved_ARepeatsDocument_SavesTheOwnNameOnly_NotTheSuffixedOne()
    {
        var repeat = Row("exhibit1 (2).pdf", "exhibit1.pdf");

        EmailAttachmentAddPlanner.IsAlreadySaved(repeat, "EXHIBIT1.PDF").Should().BeTrue();
        EmailAttachmentAddPlanner.IsAlreadySaved(repeat, "exhibit1 (2).pdf").Should().BeFalse(
            "an attachment really named 'exhibit1 (2).pdf' is a different file");
        EmailAttachmentAddPlanner.SavedNamesOf(repeat).Should().Equal("exhibit1.pdf");
        EmailAttachmentAddPlanner.SavedNamesOf(Row("exhibit1.pdf", "exhibit1_3f9a2c1b.pdf"))
            .Should().Equal(new[] { "exhibit1.pdf", "exhibit1_3f9a2c1b.pdf" }, "every other row yields both names, as before");
    }

    private static DocumentEntity Row(string documentName, string? fileName) => new()
    {
        Id = Guid.NewGuid().ToString("D"),
        Name = documentName,
        FileName = fileName,
    };
}
