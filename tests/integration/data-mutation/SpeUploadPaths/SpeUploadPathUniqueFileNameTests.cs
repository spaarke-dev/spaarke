using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SpeUploadPaths;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145: <see cref="SpeUploadPath.UniqueFileName"/>, the ONE rule (moved from the outbound
/// archive's <c>UniqueArchivePath</c>) that keeps several files stored under one owner id apart when their names repeat. The
/// outbound archive, the inbound mailbox capture and the Office email save all store through it.
/// </summary>
[Trait("status", "task-145-word-add-in-r1")]
public class SpeUploadPathUniqueFileNameTests
{
    [Fact]
    public void ANameThatOccursOnce_IsUnchanged_ARepeatedOneGetsTheNextFreeNumber()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        new[] { "report.pdf", "brief.pdf", "report.pdf", "REPORT.PDF", "notes" }
            .Select(name => SpeUploadPath.UniqueFileName(name, used))
            .Should().Equal("report.pdf", "brief.pdf", "report (2).pdf", "REPORT (3).PDF", "notes");
    }

    [Fact]
    public void TheSameNamesInTheSameOrder_GetTheSameResults_SoARetryWritesTheSamePaths()
    {
        string[] Run()
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return new[] { "a.png", "a.png", "a.png" }.Select(n => SpeUploadPath.UniqueFileName(n, used)).ToArray();
        }

        Run().Should().Equal(Run()).And.Equal("a.png", "a (2).png", "a (3).png");
    }

    [Fact]
    public void ANumberedNameAlreadyTaken_IsSkipped_AndTheResultStaysOneFlatSegment()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "x.pdf", "x (2).pdf" };

        var name = SpeUploadPath.UniqueFileName("x.pdf", used);

        name.Should().Be("x (3).pdf");
        SpeUploadPath.IsSafeSegment(name).Should().BeTrue();
        SpeUploadPath.SanitizeFileName(name).Should().Be(name, "re-sanitizing a stored name changes nothing");
    }
}
